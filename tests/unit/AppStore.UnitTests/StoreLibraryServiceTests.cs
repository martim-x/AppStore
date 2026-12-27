using System.Diagnostics;
using System.IO.Compression;
using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Project.Services;
using Project.Services.Packages;
using Xunit;

namespace AppStore.UnitTests;

public sealed class StoreLibraryServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"store-library-{Guid.NewGuid():N}");
    private readonly Guid _owner = Guid.NewGuid();
    private readonly Guid _other = Guid.NewGuid();
    private readonly App _app = new() { Price = 20m, DiscountPercent = 25m };
    private string ZipPath => Path.Combine(_root, "Packages", $"{_app.Id:D}.zip");
    private string Installation => Path.Combine(_root, "Users", $"{_owner:D}", "Apps", $"{_app.Id:D}");
    private string Exe => Path.Combine(Installation, "bin", "Demo.exe");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PostgreSqlTranslatesTheStoreReadUsingPurchasesNotLegacyLinks(bool singleCard)
    {
        // Compile the actual Npgsql projection without connecting to a database.
        using var db = new PostgreDbContext(new DbContextOptionsBuilder<PostgreDbContext>()
            .UseNpgsql("Host=unused;Database=unused;Username=unused").Options);
        var sql = PostgreSQLRepEF.QueryStore(db, _owner, singleCard ? _app.Id : null).ToQueryString();
        Assert.Contains("FROM purchases", sql);
        Assert.Contains("LEFT JOIN app_packages", sql);
        Assert.DoesNotContain("users_apps", sql);
        if (!singleCard)
            Assert.Contains("WHERE a.is_in_stock OR EXISTS", sql);
    }

    [Fact]
    public async Task OwnerKeepsLibraryAndCanOpenWithoutZipOrOriginalLocalPayload()
    {
        var data = await PublishAsync();
        var launches = new List<ProcessStartInfo>();
        var service = Service(data, launches.Add);
        var snapshot = await service.GetSnapshotAsync();
        var initial = Assert.Single(snapshot.Catalog);
        Assert.Same(initial, Assert.Single(snapshot.Library));
        Assert.Equal(17m, snapshot.Balance);
        Assert.Equal(LocalInstallationStatus.NotInstalled, initial.InstallationStatus);
        Assert.True(initial.CanInstall);
        Assert.False(initial.CanBuy);

        var progress = new List<PackageInstallProgress>();
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner,
            new InlineProgress(progress.Add))).Status);
        Assert.Equal(new PackageInstallProgress(3, 3), progress[^1]);
        File.WriteAllText(Path.Combine(Installation, "settings.ini"), "user settings");
        File.WriteAllText(Exe, "does not match the published hash");
        File.Delete(ZipPath);
        _app.IsInStock = false;

        snapshot = await service.GetSnapshotAsync();
        Assert.Empty(snapshot.Catalog);
        var installed = Assert.Single(snapshot.Library);
        Assert.False(installed.IsForSale);
        Assert.True(installed.IsOwned);
        Assert.Equal(StorePackageStatus.Missing, installed.PackageStatus);
        Assert.Equal(LocalInstallationStatus.Ready, installed.InstallationStatus);
        Assert.True(installed.CanOpen);
        Assert.False(installed.CanInstall);
        Assert.Equal(LocalInstallationStatus.Started, (await service.OpenAsync(_app.Id, _owner)).Status);
        var startInfo = Assert.Single(launches);
        Assert.Equal(Exe, startInfo.FileName);
        Assert.Equal(Path.GetDirectoryName(Exe), startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);

        // A missing publication record should not turn an installed copy into a check-only action.
        var withoutPackage = Service(new TestData(_owner, _app, null), launches.Add);
        Assert.True(Assert.Single((await withoutPackage.GetSnapshotAsync()).Library).CanOpen);
        Assert.Equal(LocalInstallationStatus.Started, (await withoutPackage.OpenAsync(_app.Id, _owner)).Status);
        Assert.Equal(2, launches.Count);
    }

    [Fact]
    public async Task ReplacingPackageKeepsInstalledEntryUntilReinstall()
    {
        var original = await PublishAsync();
        Assert.Equal(StoreInstallStatus.Installed, (await Service(original).InstallAsync(_app.Id, _owner)).Status);

        File.Delete(ZipPath);
        var replacement = await PublishAsync("new/Main.exe");
        var launches = new List<ProcessStartInfo>();
        var service = Service(replacement, launches.Add);
        Assert.True(Assert.Single((await service.GetSnapshotAsync()).Library).CanOpen);
        Assert.Equal(LocalInstallationStatus.Started, (await service.OpenAsync(_app.Id, _owner)).Status);
        Assert.Equal(Exe, Assert.Single(launches).FileName);

        Assert.Equal(LocalInstallationStatus.Removed, (await RemoveConfirmedAsync(service)).Status);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
        Assert.Equal(LocalInstallationStatus.Started, (await service.OpenAsync(_app.Id, _owner)).Status);
        Assert.Equal(Path.Combine(Installation, "new", "Main.exe"), launches.Last().FileName);
    }

    [Fact]
    public async Task InvalidInstalledEntryNeverFallsBackToAnotherExecutable()
    {
        var service = Service(await PublishAsync(), _ => Assert.Fail("Unexpected launch"));
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
        File.WriteAllText(Path.Combine(Installation, ".appstore-entry"), "../other.exe");
        Assert.False(Assert.Single((await service.GetSnapshotAsync()).Library).CanOpen);
        Assert.Equal(LocalInstallationStatus.MissingExecutable, (await service.OpenAsync(_app.Id, _owner)).Status);
    }

    [Fact]
    public async Task MissingExeDoesNotOverwriteFilesAndOwnerCanReinstallAfterRemovalAndWithdrawal()
    {
        var data = await PublishAsync();
        var service = Service(data);
        _app.IsInStock = false;
        Directory.CreateDirectory(Installation);
        var settings = Path.Combine(Installation, "settings.ini");
        File.WriteAllText(settings, "keep me");

        var entry = (await service.GetCardAsync(_app.Id))!.Entry;
        Assert.Equal(StorePackageStatus.Available, entry.PackageStatus);
        Assert.Equal(LocalInstallationStatus.MissingExecutable, entry.InstallationStatus);
        Assert.False(entry.CanOpen);
        Assert.False(entry.CanInstall);
        Assert.True(entry.CanRemove);
        Assert.Equal(LocalInstallationStatus.MissingExecutable, (await service.OpenAsync(_app.Id, _owner)).Status);
        Assert.Equal(StoreInstallStatus.InstallationBlocked, (await service.InstallAsync(_app.Id, _owner)).Status);
        Assert.Equal("keep me", File.ReadAllText(settings));

        Assert.Equal(LocalInstallationStatus.Removed, (await RemoveConfirmedAsync(service)).Status);
        var removed = (await service.GetCardAsync(_app.Id))!.Entry;
        Assert.True(removed.IsOwned);
        Assert.True(removed.CanInstall);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
        Assert.True(File.Exists(Exe));
        Assert.True(File.Exists(ZipPath));
    }

    [Fact]
    public async Task CorruptPayloadDetectedAtInstallBlocksFutureAttemptsUntilZipIsRestored()
    {
        var data = await PublishAsync();
        var service = Service(data);
        var original = File.ReadAllBytes(ZipPath);
        File.Delete(ZipPath);
        WriteZip(new byte[] { 4, 5, 6 }); // Valid same-size ZIP, but different published payload.
        Assert.Equal(original.Length, new FileInfo(ZipPath).Length);
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.CanInstall);

        var failure = await service.InstallAsync(_app.Id, _owner);
        Assert.Equal(StoreInstallStatus.PackageUnavailable, failure.Status);
        Assert.Equal(PackageValidationError.PayloadHashMismatch, Assert.IsType<PackageValidationException>(failure.Error).Error);
        Assert.False(Directory.Exists(Installation));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Installation)!));
        var failed = (await service.GetCardAsync(_app.Id))!.Entry;
        Assert.True(failed.IsOwned);
        Assert.Equal(StorePackageStatus.Invalid, failed.PackageStatus);
        Assert.False(failed.CanInstall);

        File.WriteAllBytes(ZipPath, original);
        File.SetLastWriteTimeUtc(ZipPath, DateTime.UtcNow.AddMinutes(2));
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.CanInstall);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
    }

    [Fact]
    public async Task StructuralAndSizeFailuresAreIndependentOfLocalStorageFailure()
    {
        var data = await PublishAsync();
        var service = Service(data);
        var original = File.ReadAllBytes(ZipPath);
        File.WriteAllBytes(ZipPath, new byte[original.Length]);
        File.WriteAllText(Path.Combine(_root, "Users"), "not a directory");
        var broken = await service.GetSnapshotAsync();
        var entry = Assert.Single(broken.Library);
        Assert.True(broken.InstallationStorageUnavailable);
        Assert.Equal(LocalInstallationStatus.StorageUnavailable, entry.InstallationStatus);
        Assert.Equal(StorePackageStatus.Invalid, entry.PackageStatus);
        Assert.True(entry.IsForSale);

        File.Delete(Path.Combine(_root, "Users"));
        File.WriteAllBytes(ZipPath, original.Concat(new byte[] { 0 }).ToArray());
        entry = (await service.GetCardAsync(_app.Id))!.Entry;
        Assert.Equal(LocalInstallationStatus.NotInstalled, entry.InstallationStatus);
        Assert.Equal(StorePackageStatus.Invalid, entry.PackageStatus);
    }

    [Fact]
    public async Task PackageAccessFailureIsDistinguishedFromMissingAndDoesNotStickAfterRepair()
    {
        var data = await PublishAsync();
        var service = Service(data);
        var backup = ZipPath + ".bak";
        File.Move(ZipPath, backup);
        Directory.CreateDirectory(ZipPath);
        Assert.Equal(StorePackageStatus.Inaccessible, (await service.GetCardAsync(_app.Id))!.Entry.PackageStatus);
        Directory.Delete(ZipPath);
        Assert.Equal(StorePackageStatus.Missing, (await service.GetCardAsync(_app.Id))!.Entry.PackageStatus);
        File.Move(backup, ZipPath);
        Assert.Equal(StorePackageStatus.Available, (await service.GetCardAsync(_app.Id))!.Entry.PackageStatus);
    }

    [Fact]
    public async Task CancellationKeepsRightAndLeavesNoCompletedOrStagingInstallation()
    {
        var data = await PublishAsync();
        var service = Service(data);
        using var cts = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(_app.Id, _owner,
            new InlineProgress(_ => cts.Cancel()), cts.Token));
        Assert.False(Directory.Exists(Installation));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Installation)!));
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.CanInstall);
    }

    [Fact]
    public async Task StaleAccountOrRevokedRightCannotTouchALocalInstallation()
    {
        var data = await PublishAsync();
        var launches = new List<ProcessStartInfo>();
        var service = Service(data, launches.Add);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);

        data.Owner = _other; // Even if the new user also owns the app, the old action cannot run.
        data.Sessions.SetCurrentUser(_other);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.OpenAsync(_app.Id, _owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareRemovalAsync(_app.Id, _owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.InstallAsync(_app.Id, _owner));

        data.Sessions.SetCurrentUser(_owner); // The former owner no longer has a purchase.
        var unowned = (await service.GetCardAsync(_app.Id))!.Entry;
        Assert.False(unowned.IsOwned);
        Assert.Null(unowned.InstallationStatus);
        Assert.True(unowned.CanBuy);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.OpenAsync(_app.Id, _owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PrepareRemovalAsync(_app.Id, _owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.InstallAsync(_app.Id, _owner));
        Assert.Empty(launches);
        Assert.True(File.Exists(Exe));
    }

    [Fact]
    public async Task LogoutAndReloginDuringEntitlementCheckInvalidateInFlightOperation()
    {
        var data = await PublishAsync();
        var service = Service(data);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        data.BeforeReadOwned = async () => { started.SetResult(); await release.Task; };
        var operation = service.InstallAsync(_app.Id, _owner);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        data.Sessions.SetCurrentUser(null);
        data.Sessions.SetCurrentUser(_owner);
        release.SetResult();
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => operation);
        Assert.False(Directory.Exists(Installation));
    }

    [Fact]
    public async Task SwitchingAccountDuringExtractionCancelsTheOldInstallation()
    {
        var data = await PublishAsync();
        var service = Service(data);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(_app.Id, _owner,
            new InlineProgress(_ => data.Sessions.SetCurrentUser(_other))));
        Assert.False(Directory.Exists(Installation));
        Assert.Empty(Directory.GetDirectories(Path.GetDirectoryName(Installation)!));
    }

    [Fact]
    public async Task RemovingWithMissingZipRequiresFreshWarningAndPreservesOwnership()
    {
        var data = await PublishAsync();
        var service = Service(data);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
        var prepare = Assert.IsType<StoreRemovalPreparation>(await service.PrepareRemovalAsync(_app.Id, _owner));
        Assert.False(prepare.RequiresWarning);
        var bytes = File.ReadAllBytes(ZipPath);
        File.Delete(ZipPath);
        var changed = await service.ConfirmRemovalAsync(prepare);
        Assert.Null(changed.Result);
        Assert.True(File.Exists(Exe));
        var warned = Assert.IsType<StoreRemovalPreparation>(changed.NewConfirmation);
        Assert.True(warned.RequiresWarning);
        // Cancel by not consuming the new preparation: both files and ownership remain.
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.IsOwned);
        Assert.Equal(17m, await service.GetBalanceAsync());
        Assert.Equal(LocalInstallationStatus.Removed, (await service.ConfirmRemovalAsync(warned)).Result!.Status);
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.IsOwned);
        Assert.Equal(17m, await service.GetBalanceAsync());
        File.WriteAllBytes(ZipPath, bytes);
        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
    }

    [Fact]
    public async Task RemovalConfirmationCannotSurviveLogoutAndRelogin()
    {
        var data = await PublishAsync(); var service = Service(data);
        await service.InstallAsync(_app.Id, _owner);
        var prepare = Assert.IsType<StoreRemovalPreparation>(await service.PrepareRemovalAsync(_app.Id, _owner));
        data.Sessions.SetCurrentUser(_other);data.Sessions.SetCurrentUser(_owner);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(()=>service.ConfirmRemovalAsync(prepare));
        Assert.True(File.Exists(Exe));
    }

    [Fact]
    public async Task ReplacementInstallationInvalidatesConfirmation()
    {
        var data = await PublishAsync();var service = Service(data);
        await service.InstallAsync(_app.Id, _owner);
        var prepare = Assert.IsType<StoreRemovalPreparation>(await service.PrepareRemovalAsync(_app.Id, _owner));
        Directory.Move(Installation, Installation+"-old");
        await service.InstallAsync(_app.Id, _owner);
        var refused = await service.ConfirmRemovalAsync(prepare);
        Assert.Equal(LocalInstallationStatus.InstallationUnavailable, refused.Result!.Status);
        Assert.Null(refused.NewConfirmation);
        Assert.True(File.Exists(Exe));
    }

    [Fact]
    public async Task MissingExeRemainsRemovableAndPackageIsNeverDeleted()
    {
        var data = await PublishAsync();var service = Service(data);
        await service.InstallAsync(_app.Id, _owner);File.Delete(Exe);
        var prepare = Assert.IsType<StoreRemovalPreparation>(await service.PrepareRemovalAsync(_app.Id, _owner));
        Assert.False(prepare.RequiresWarning);
        Assert.Equal(LocalInstallationStatus.Removed, (await service.ConfirmRemovalAsync(prepare)).Result!.Status);
        Assert.True(File.Exists(ZipPath));
        Assert.Equal(17m, await service.GetBalanceAsync());
        Assert.True((await service.GetCardAsync(_app.Id))!.Entry.IsOwned);
        Assert.NotEqual(LocalInstallationStatus.Removed, (await service.ConfirmRemovalAsync(prepare)).Result!.Status);
    }

    [Fact]
    public async Task RatingRequiresAReadyInstallationForTheCurrentOwner()
    {
        var data = await PublishAsync();
        var service = Service(data);
        Assert.False(await service.RateInstalledAppAsync(_app.Id, 4, _owner));
        Assert.Null(data.SavedRating);

        Assert.Equal(StoreInstallStatus.Installed, (await service.InstallAsync(_app.Id, _owner)).Status);
        Assert.True(await service.RateInstalledAppAsync(_app.Id, 4, _owner));
        Assert.Equal(4, data.SavedRating);

        data.Sessions.SetCurrentUser(_other);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RateInstalledAppAsync(_app.Id, 1, _owner));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RateInstalledAppAsync(_app.Id, 1, _other));

        data.Sessions.SetCurrentUser(_owner);
        Assert.Equal(LocalInstallationStatus.Removed, (await RemoveConfirmedAsync(service)).Status);
        Assert.False(await service.RateInstalledAppAsync(_app.Id, 1, _owner));
        Assert.Equal(4, data.SavedRating);
    }

    private async Task<LocalInstallationResult> RemoveConfirmedAsync(StoreLibraryService service)
    {
        var confirmation = await service.PrepareRemovalAsync(_app.Id, _owner);
        Assert.NotNull(confirmation);
        return (await service.ConfirmRemovalAsync(confirmation!)).Result!;
    }

    private StoreLibraryService Service(TestData data, Action<ProcessStartInfo>? start = null) =>
        new(data, _root, new LocalInstallationService(start));

    private async Task<TestData> PublishAsync(string entry = "bin/Demo.exe")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ZipPath)!);
        WriteZip(new byte[] { 1, 2, 3 }, entry);
        var result = await new PackageArchiveService().CheckZipAsync(ZipPath);
        return new TestData(_owner, _app, new AppPackage
        {
            AppId = _app.Id, EntryExePath = result.EntryExePath!, ZipSizeBytes = result.ZipSizeBytes,
            UnpackedSizeBytes = result.UnpackedSizeBytes, PayloadSha256 = result.PayloadSha256
        });
    }

    private void WriteZip(byte[] bytes, string entry = "bin/Demo.exe")
    {
        using var zip = ZipFile.Open(ZipPath, ZipArchiveMode.Create);
        using var exe = zip.CreateEntry(entry, CompressionLevel.NoCompression).Open();
        exe.Write(bytes);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private sealed class InlineProgress(Action<PackageInstallProgress> report) : IProgress<PackageInstallProgress>
    {
        public void Report(PackageInstallProgress value) => report(value);
    }

    private sealed class TestData(Guid owner, App app, AppPackage? package) : IStoreLibraryData
    {
        public Guid Owner { get; set; } = owner;
        public StoreSessions Sessions { get; } = new(owner);
        public Func<Task>? BeforeReadOwned { get; set; }
        public Task<decimal?> ReadBalanceAsync(Guid userId, CancellationToken ct) =>
            Task.FromResult<decimal?>(userId == Guid.Empty ? null : 17m);
        public Task<List<StoreRow>> ReadStoreAsync(Guid userId, Guid? appId, CancellationToken ct) =>
            Task.FromResult(appId == app.Id || (appId is null && (app.IsInStock || userId == Owner))
                ? new List<StoreRow> { new(app, package, userId == Owner, null) } : new List<StoreRow>());
        public async Task<StoreOwnedApp?> ReadOwnedAsync(Guid userId, Guid appId, CancellationToken ct)
        {
            if (BeforeReadOwned is not null)
                await BeforeReadOwned();
            return userId == Owner && appId == app.Id ? new(package) : null;
        }
        public int? SavedRating { get; private set; }
        public void SaveRating(StoreSession session, Guid appId, int value)
        {
            Sessions.EnsureCurrent(session);
            Assert.Equal(Owner, session.UserId);
            Assert.Equal(app.Id, appId);
            SavedRating = value;
        }
    }
}
