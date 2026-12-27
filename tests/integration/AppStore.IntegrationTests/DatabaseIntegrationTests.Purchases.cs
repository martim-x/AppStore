using System.Data.Common;
using System.IO.Compression;
using AppStore.Core.Configuration;
using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Project.Services;
using Project.Services.Packages;
using Xunit;

namespace AppStore.IntegrationTests;

public partial class DatabaseIntegrationTests
{
    [Fact]
    public async Task Purchase_KnownBadPackageBlocksAnotherBuyerUntilRepair()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var owner = await scenario.AddBuyerAsync(25m);
        var other = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        scenario.Login(_authService, owner);
        var purchases = new PurchaseService(_repository, scenario.StorageRoot);
        var library = new StoreLibraryService(_repository, scenario.StorageRoot);
        Assert.Equal(PurchaseStatus.Purchased, (await purchases.PurchaseAsync(app.Id, 10m)).Status);
        var path = scenario.ZipPath(app.Id);
        var original = await File.ReadAllBytesAsync(path);
        var damaged = original.ToArray();
        var offset = 30 + BitConverter.ToUInt16(damaged, 26) + BitConverter.ToUInt16(damaged, 28);
        damaged[offset] ^= 0xff; // Headers and length are unchanged; extraction discovers the damage.
        await File.WriteAllBytesAsync(path, damaged);
        Assert.Equal(StoreInstallStatus.PackageUnavailable, (await library.InstallAsync(app.Id, owner.Id)).Status);
        await scenario.AssertWalletAsync(owner, 15m, (app.Id, 10m));
        scenario.Login(_authService, other);
        Assert.Equal(PurchaseStatus.PackageInvalid, (await purchases.PurchaseAsync(app.Id, 10m)).Status);
        await scenario.AssertWalletAsync(other, 25m);
        await File.WriteAllBytesAsync(path, original);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(3));
        Assert.Equal(PurchaseStatus.Purchased, (await purchases.PurchaseAsync(app.Id, 10m)).Status);
        await scenario.AssertWalletAsync(other, 15m, (app.Id, 10m));
    }

    [Fact]
    public async Task Purchase_ConfirmedForOtherAccountCannotChargeCurrentWallet()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var first = await scenario.AddBuyerAsync(25m);
        var other = await scenario.AddBuyerAsync(30m);
        var app = await scenario.AddAppAsync(10m);
        scenario.Login(_authService, first);
        var purchases = new PurchaseService(_repository, scenario.StorageRoot);
        _authService.Logout();
        scenario.Login(_authService, other);
        Assert.Equal(PurchaseStatus.NotAuthenticated, (await purchases.PurchaseAsync(app.Id, 10m, first.Id)).Status);
        await scenario.AssertWalletAsync(first, 25m);
        await scenario.AssertWalletAsync(other, 30m);
        Assert.Equal(PurchaseStatus.Purchased, (await purchases.PurchaseAsync(app.Id, 10m, other.Id)).Status);
        await scenario.AssertWalletAsync(other, 20m, (app.Id, 10m));
    }

    [Fact]
    public async Task Purchase_RejectsMissingPublishedEntryEvenWhenZipIsReadable()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        scenario.Login(_authService, buyer);
        await _dbContext.AppPackages.Where(p => p.AppId == app.Id).ExecuteUpdateAsync(s =>
            s.SetProperty(p => p.EntryExePath, "missing.exe"));
        var result = await new PurchaseService(_repository, scenario.StorageRoot).PurchaseAsync(app.Id, 10m);
        Assert.Equal(PurchaseStatus.PackageInvalid, result.Status);
        await scenario.AssertWalletAsync(buyer, 25m);
    }

    [Fact]
    public async Task Purchase_FreeAppAtZeroBalance_GrantsRightWithoutInstallation()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(0m);
        var app = await scenario.AddAppAsync(0m);
        // A readable ZIP is enough for purchase; only the installer compares the payload hash.
        await _dbContext.AppPackages.Where(p => p.AppId == app.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(p => p.PayloadSha256, new string('0', 64)));
        scenario.Login(_authService, buyer);
        IPurchaseService service = new PurchaseService(_repository, scenario.StorageRoot);

        var result = await service.PurchaseAsync(app.Id, 0m);

        Assert.Equal(PurchaseStatus.Purchased, result.Status);
        Assert.Equal(0m, result.Balance);
        Assert.Equal(0m, result.PricePaid);
        await scenario.AssertWalletAsync(buyer, 0m, (app.Id, 0m));
        Assert.False(await _dbContext.UserAppLinks.AnyAsync(link => link.UserId == buyer.Id));
    }

    [Theory]
    [InlineData(true, PurchaseStatus.AlreadyOwned)]
    [InlineData(false, PurchaseStatus.InsufficientFunds)]
    public async Task Purchase_ConcurrentTransactions_SpendTheWalletOnlyOnce(bool sameApp, PurchaseStatus otherStatus)
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(15m);
        var firstApp = await scenario.AddAppAsync(20m, 50m);
        var secondApp = sameApp ? firstApp : await scenario.AddAppAsync(10m);
        var gate = new PurchaseTransactionGate();
        await using var firstDb = scenario.OpenContext(gate);
        await using var secondDb = scenario.OpenContext(gate);
        var (first, _, _) = scenario.OpenSession(firstDb, buyer);
        var (second, _, _) = scenario.OpenSession(secondDb, buyer);

        var firstCall = first.PurchaseAsync(firstApp.Id, 10m);
        var secondCall = second.PurchaseAsync(secondApp.Id, 10m);
        var results = await Task.WhenAll(firstCall, secondCall);

        Assert.NotEqual(gate.BackendIds[0], gate.BackendIds[1]);
        var winner = Assert.Single(results, r => r.Status == PurchaseStatus.Purchased);
        var other = Assert.Single(results, r => r.Status == otherStatus);
        Assert.Equal(10m, winner.PricePaid);
        Assert.Equal(sameApp ? 10m : (decimal?)null, other.PricePaid);
        Assert.All(results, result => Assert.Equal(5m, result.Balance));
        var purchasedApp = results[0] == winner ? firstApp : secondApp;
        await scenario.AssertWalletAsync(buyer, 5m, (purchasedApp.Id, 10m));
    }

    [Fact]
    public async Task Purchase_ExistingRightSurvivesWithdrawalAndMissingZip_AndStaysWithBuyer()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(30m);
        var otherBuyer = await scenario.AddBuyerAsync(30m);
        var app = await scenario.AddAppAsync(12.34m);
        await using var db = scenario.OpenContext();
        var (service, auth, _) = scenario.OpenSession(db, buyer);
        Assert.Equal(PurchaseStatus.Purchased, (await service.PurchaseAsync(app.Id, 12.34m)).Status);

        await _dbContext.Apps.Where(a => a.Id == app.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(a => a.IsInStock, false).SetProperty(a => a.Price, 99m));
        File.Delete(scenario.ZipPath(app.Id));
        var repeat = await service.PurchaseAsync(app.Id, 0m);
        Assert.Equal(new PurchaseResult(PurchaseStatus.AlreadyOwned, 17.66m, PricePaid: 12.34m), repeat);

        auth.Logout();
        Assert.Equal(PurchaseStatus.NotAuthenticated, (await service.PurchaseAsync(app.Id, 0m)).Status);
        await using var otherDb = scenario.OpenContext();
        var (otherService, _, _) = scenario.OpenSession(otherDb, otherBuyer);
        Assert.Equal(PurchaseStatus.NotForSale, (await otherService.PurchaseAsync(app.Id, 99m)).Status);
        await scenario.AssertWalletAsync(buyer, 17.66m, (app.Id, 12.34m));
        await scenario.AssertWalletAsync(otherBuyer, 30m);
    }

    [Theory]
    [InlineData(false, PurchaseStatus.PriceChanged)]
    [InlineData(true, PurchaseStatus.NotForSale)]
    public async Task Purchase_RejectsUpdatedOfferDespiteTrackedCard(bool delisted, PurchaseStatus expected)
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(20m, 50m);
        await using var db = scenario.OpenContext();
        var (service, _, repo) = scenario.OpenSession(db, buyer);
        Assert.Equal(10m, repo.GetAppById(app.Id)!.FinalPrice);

        await _dbContext.Apps.Where(a => a.Id == app.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(a => a.DiscountPercent, 25m).SetProperty(a => a.IsInStock, !delisted));
        var result = await service.PurchaseAsync(app.Id, 10m);

        Assert.Equal(expected, result.Status);
        Assert.Equal(25m, result.Balance);
        if (!delisted)
            Assert.Equal(15m, result.CurrentPrice);
        await scenario.AssertWalletAsync(buyer, 25m);
    }

    [Theory]
    [InlineData(PurchaseStatus.PackageMissing)]
    [InlineData(PurchaseStatus.PackageInvalid)]
    [InlineData(PurchaseStatus.PackageInaccessible)]
    [InlineData(PurchaseStatus.PackageNotPublished)]
    public async Task Purchase_UnavailablePackageDoesNotDebit(PurchaseStatus expected)
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        var path = scenario.ZipPath(app.Id);
        switch (expected)
        {
            case PurchaseStatus.PackageMissing: File.Delete(path); break;
            case PurchaseStatus.PackageInvalid: await File.WriteAllTextAsync(path, "not a zip"); break;
            case PurchaseStatus.PackageInaccessible:
                File.Delete(path);
                Directory.CreateDirectory(path);
                break;
            case PurchaseStatus.PackageNotPublished:
                await _dbContext.AppPackages.Where(p => p.AppId == app.Id).ExecuteDeleteAsync();
                break;
        }
        await using var db = scenario.OpenContext();
        var (service, _, _) = scenario.OpenSession(db, buyer);

        Assert.Equal(expected, (await service.PurchaseAsync(app.Id, 10m)).Status);
        await scenario.AssertWalletAsync(buyer, 25m);
    }

    [Fact]
    public async Task Purchase_ProfileUpdateAndTrackedWalletReadUsePersistedBalance()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        await using var db = scenario.OpenContext();
        var (service, auth, repo) = scenario.OpenSession(db, buyer);
        await using var otherDb = scenario.OpenContext();
        var (_, otherAuth, otherRepo) = scenario.OpenSession(otherDb, buyer);
        Assert.Equal("light", otherDb.UserProfiles.Single(p => p.UserId == buyer.Id).Theme);
        Assert.Equal(25m, auth.CurrentUser!.Balance);
        Assert.Equal(25m, otherAuth.CurrentUser!.Balance);

        Assert.Equal(15m, (await service.PurchaseAsync(app.Id, 10m)).Balance);
        Assert.Equal(15m, otherRepo.GetAllUsers().Single(u => u.Id == buyer.Id).Balance);
        auth.UpdatePreferences("en", "dark");
        Assert.Equal(15m, auth.CurrentUser.Balance);
        Assert.Equal(15m, repo.GetUserByLogin(buyer.Login)!.Balance);
        Assert.Equal(15m, otherRepo.GetUserByLogin(buyer.Login)!.Balance);
        Assert.Equal("dark", otherRepo.GetUserByLogin(buyer.Login)!.Theme);
        await scenario.AssertWalletAsync(buyer, 15m, (app.Id, 10m));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Purchase_CancellationOrErrorAfterWrites_RollsBackBothChanges(bool cancel)
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        using var cts = new CancellationTokenSource();
        var fault = new PurchaseSaveFault(cancel, cts, scenario.ZipPath(app.Id));
        await using var db = scenario.OpenContext(fault);
        var (service, _, _) = scenario.OpenSession(db, buyer);

        if (cancel)
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PurchaseAsync(app.Id, 10m, cts.Token));
        else
            Assert.Equal(PurchaseSaveFault.Message, (await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.PurchaseAsync(app.Id, 10m))).Message);

        Assert.True(fault.Triggered);
        await scenario.AssertWalletAsync(buyer, 25m);
        var retry = await service.PurchaseAsync(app.Id, 10m);
        Assert.Equal(PurchaseStatus.Purchased, retry.Status);
        await scenario.AssertWalletAsync(buyer, 15m, (app.Id, 10m));
    }

    [Fact]
    public async Task Purchase_RetryAfterMissingCommitAcknowledgementDoesNotDebitTwice()
    {
        await using var scenario = new PurchaseScenario(_dbContext);
        var buyer = await scenario.AddBuyerAsync(25m);
        var app = await scenario.AddAppAsync(10m);
        var fault = new PurchaseCommitTimeout();
        await using var db = scenario.OpenContext(fault);
        var (service, _, _) = scenario.OpenSession(db, buyer);

        var result = await service.PurchaseAsync(app.Id, 10m);

        Assert.True(fault.Triggered);
        Assert.Equal(new PurchaseResult(PurchaseStatus.AlreadyOwned, 15m, PricePaid: 10m), result);
        await scenario.AssertWalletAsync(buyer, 15m, (app.Id, 10m));
    }

    private sealed class PurchaseTransactionGate : DbTransactionInterceptor
    {
        private readonly TaskCompletionSource _bothStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrivals;
        public int[] BackendIds { get; } = new int[2];

        public override async ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection,
            TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default)
        {
            var arrival = Interlocked.Increment(ref _arrivals);
            if (arrival <= BackendIds.Length)
            {
                BackendIds[arrival - 1] = ((NpgsqlConnection)connection).ProcessID;
                if (arrival == BackendIds.Length)
                    _bothStarted.SetResult();
                await _bothStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            return result;
        }
    }

    private sealed class PurchaseSaveFault(bool cancel, CancellationTokenSource cts, string zipPath) : SaveChangesInterceptor
    {
        public const string Message = "Test fault after writing purchase and balance.";
        public bool Triggered { get; private set; }

        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!Triggered)
            {
                Assert.Equal(2, result);
                if (OperatingSystem.IsWindows())
                    Assert.Throws<IOException>(() => { using var file = File.Open(zipPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None); });
                Triggered = true;
                if (cancel)
                    cts.Cancel();
                else
                    throw new InvalidOperationException(Message);
            }
            return ValueTask.FromResult(result);
        }
    }

    private sealed class PurchaseCommitTimeout : DbTransactionInterceptor
    {
        public bool Triggered { get; private set; }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (!Triggered)
            {
                Triggered = true;
                throw new TimeoutException("Test timeout after PostgreSQL committed.");
            }
            return Task.CompletedTask;
        }
    }

    private sealed class PurchaseScenario(PostgreDbContext db) : IAsyncDisposable
    {
        private const string Password = "purchase-test-password";
        private static readonly string PasswordHash = new BCryptHasher().HashPassword(Password);
        public string StorageRoot { get; } = Path.Combine(AppContext.BaseDirectory, $"purchase-{Guid.NewGuid():N}");
        private readonly List<Guid> _userIds = new();
        private readonly List<Guid> _appIds = new();

        public PostgreDbContext OpenContext(params IInterceptor[] interceptors)
        {
            var options = new DbContextOptionsBuilder<PostgreDbContext>()
                .UseNpgsql(Settings.Instance.ConnectionString, npgsql => npgsql.EnableRetryOnFailure())
                .AddInterceptors(interceptors)
                .Options;
            return new PostgreDbContext(options);
        }

        public (IPurchaseService Service, AuthService Auth, PostgreSQLRepEF Repository) OpenSession(
            PostgreDbContext context, User buyer)
        {
            var repo = new PostgreSQLRepEF(context, Guid.Empty);
            var auth = new AuthService(repo, new BCryptHasher(), new SHA256Hasher());
            Login(auth, buyer);
            return (new PurchaseService(repo, StorageRoot), auth, repo);
        }

        public void Login(IAuthService auth, User buyer) => Assert.Equal(buyer.Id, auth.Login(buyer.Login, Password)?.Id);

        public async Task<User> AddBuyerAsync(decimal balance)
        {
            var user = new User { Login = $"buy_{Guid.NewGuid():N}", PasswordHash = PasswordHash, Balance = balance };
            _userIds.Add(user.Id);
            var profile = new UserProfile { UserId = user.Id };
            user.ProfileId = profile.Id;
            db.UserProfiles.Add(profile);
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return user;
        }

        public async Task<App> AddAppAsync(decimal price, decimal? discount = null)
        {
            var app = NewCard("Purchase integration test");
            app.IsInStock = true;
            app.Price = price;
            app.DiscountPercent = discount;
            _appIds.Add(app.Id);
            db.Apps.Add(app);
            Directory.CreateDirectory(Path.Combine(StorageRoot, "Packages"));
            using (var zip = ZipFile.Open(ZipPath(app.Id), ZipArchiveMode.Create))
            using (var entry = zip.CreateEntry("bin/Demo.exe").Open())
                entry.Write(new byte[] { 1, 2, 3 });
            var archive = await new PackageArchiveService().CheckZipAsync(ZipPath(app.Id));
            db.AppPackages.Add(new AppPackage
            {
                AppId = app.Id, ZipSizeBytes = archive.ZipSizeBytes,
                UnpackedSizeBytes = archive.UnpackedSizeBytes, PayloadSha256 = archive.PayloadSha256,
                EntryExePath = "bin/Demo.exe"
            });
            await db.SaveChangesAsync();
            return app;
        }

        public string ZipPath(Guid appId) => Path.Combine(StorageRoot, "Packages", $"{appId:D}.zip");

        public async Task AssertWalletAsync(User buyer, decimal balance, params (Guid AppId, decimal Price)[] rights)
        {
            Assert.Equal(balance, await db.Users.Where(u => u.Id == buyer.Id).Select(u => u.Balance).SingleAsync());
            var saved = await db.Purchases.AsNoTracking().Where(p => p.UserId == buyer.Id).ToListAsync();
            Assert.Equal(rights.OrderBy(p => p.AppId), saved.OrderBy(p => p.AppId).Select(p => (p.AppId, p.PricePaid)));
        }

        public async ValueTask DisposeAsync()
        {
            db.ChangeTracker.Clear();
            try
            {
                await db.Purchases.Where(p => _userIds.Contains(p.UserId)).ExecuteDeleteAsync();
                await db.AppPackages.Where(p => _appIds.Contains(p.AppId)).ExecuteDeleteAsync();
                await db.Apps.Where(a => _appIds.Contains(a.Id)).ExecuteDeleteAsync();
                await db.Users.Where(u => _userIds.Contains(u.Id)).ExecuteDeleteAsync();
            }
            finally
            {
                if (Directory.Exists(StorageRoot))
                    Directory.Delete(StorageRoot, recursive: true);
            }
        }
    }
}
