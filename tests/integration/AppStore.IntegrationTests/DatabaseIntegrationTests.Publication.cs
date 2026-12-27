using System;
using System.Data.Common;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AppStore.Core.Configuration;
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
    public async Task Publication_NewCardAndTagsUseTheValidatedStoreCopy()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        app.SizeMB = double.NaN;
        app.Tags.Add(scenario.Tag("new"));
        var source = scenario.Zip("bin/Game.exe", "bin/helper.dll");
        var before = await new PackageArchiveService().CheckZipAsync(source);
        var publisher = scenario.Publisher(AdminId());

        await publisher.PublishAsync(app, false, source, "bin/Game.exe");
        File.Delete(source);

        var package = Assert.IsType<AppPackage>(publisher.GetPackage(app.Id));
        var copy = await new PackageArchiveService().CheckZipAsync(scenario.FinalPath);
        Assert.Equal(before.PayloadSha256, copy.PayloadSha256);
        Assert.Equal(copy.PayloadSha256, package.PayloadSha256);
        Assert.Equal(copy.ZipSizeBytes, package.ZipSizeBytes);
        Assert.Equal(copy.UnpackedSizeBytes, package.UnpackedSizeBytes);
        Assert.Equal("bin/Game.exe", package.EntryExePath);
        var persisted = await _dbContext.Apps.AsNoTracking().SingleAsync(a => a.Id == app.Id);
        Assert.Equal(app.FullName, persisted.FullName);
        Assert.Equal(package.ZipSizeBytes / (1024d * 1024d), persisted.SizeMB);
        Assert.True(persisted.SizeMB > 0);
        Assert.Equal(new[] { scenario.Tag("new") }, await scenario.ReadTagsAsync());
        Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
    }

    [Fact]
    public async Task Publication_AttachesToAnExistingCardButNeverReplacesItsPackage()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var repository = scenario.Repository(AdminId());
        app.Tags.Add(scenario.Tag("old"));
        repository.AddApp(app);
        app.FullName = "Edited card";
        app.Tags = new() { scenario.Tag("new"), " " + scenario.Tag("new") + " " };
        var publisher = new PackagePublicationService(repository, scenario.Root);
        await publisher.PublishAsync(app, true, scenario.Zip("bin/A.exe", "bin/B.exe"), "bin/B.exe");
        var published = File.ReadAllBytes(scenario.FinalPath);

        app.FullName = "Must not be persisted";
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            publisher.PublishAsync(app, true, scenario.Zip("Other.exe"), "Other.exe"));

        Assert.Equal(published, File.ReadAllBytes(scenario.FinalPath));
        Assert.Equal("bin/B.exe", publisher.GetPackage(app.Id)!.EntryExePath);
        Assert.Equal("Edited card", await _dbContext.Apps.Where(a => a.Id == app.Id).Select(a => a.FullName).SingleAsync());
        Assert.Equal(new[] { scenario.Tag("new") }, await scenario.ReadTagsAsync());
        Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
    }

    [Fact]
    public async Task Publication_ExplicitReplacementPreservesPurchaseAndRejectsStaleEditor()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var adminId = AdminId();
        var publisher = scenario.Publisher(adminId);
        await publisher.PublishAsync(app, false, scenario.Zip("old/Game.exe"), "old/Game.exe");
        var old = Assert.IsType<AppPackage>(publisher.GetPackage(app.Id));
        _dbContext.Purchases.Add(new Purchase
        {
            UserId = adminId, AppId = app.Id, PricePaid = 0, PurchasedAt = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync();

        var library = new StoreLibraryService(scenario.Repository(adminId), scenario.Root);
        Assert.Equal(StoreInstallStatus.Installed, (await library.InstallAsync(app.Id, adminId)).Status);
        var installedFile = Path.Combine(scenario.Root, "Users", adminId.ToString("D"), "Apps", app.Id.ToString("D"), "old", "Game.exe");
        Assert.True(File.Exists(installedFile));
        File.WriteAllText(installedFile, "existing installation");

        var replacement = scenario.Zip("new/Game.exe", "data.txt");
        var expectedBytes = File.ReadAllBytes(replacement);
        await publisher.ReplaceAsync(app, replacement, "new/Game.exe", old);
        var current = Assert.IsType<AppPackage>(publisher.GetPackage(app.Id));
        Assert.Equal("new/Game.exe", current.EntryExePath);
        Assert.NotEqual(old.PayloadSha256, current.PayloadSha256);
        Assert.Equal(expectedBytes, File.ReadAllBytes(scenario.FinalPath));
        Assert.Equal("existing installation", File.ReadAllText(installedFile));
        Assert.True((await library.GetCardAsync(app.Id))!.Entry.CanOpen);
        Assert.True(await _dbContext.Purchases.AnyAsync(p => p.UserId == adminId && p.AppId == app.Id));
        Assert.Equal(new[] { scenario.FinalPath }, Directory.GetFiles(Path.GetDirectoryName(scenario.FinalPath)!));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            publisher.ReplaceAsync(app, scenario.Zip("stale.exe"), "stale.exe", old));
        await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.UpdateMetadataAsync(app, old));
        Assert.Equal(expectedBytes, File.ReadAllBytes(scenario.FinalPath));
        Assert.Equal(current.PayloadSha256, publisher.GetPackage(app.Id)!.PayloadSha256);
    }

    [Fact]
    public async Task Publication_ReplacementRollbackRestoresOriginalZip()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var publisher = scenario.Publisher(AdminId());
        await publisher.PublishAsync(app, false, scenario.Zip("old.exe"), "old.exe");
        var old = Assert.IsType<AppPackage>(publisher.GetPackage(app.Id));
        var originalBytes = File.ReadAllBytes(scenario.FinalPath);
        var fault = new PublicationCommitFault(scenario.FinalPath, transient: false, afterCommit: false);
        var failing = scenario.Publisher(AdminId(), fault);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failing.ReplaceAsync(app, scenario.Zip("new.exe"), "new.exe", old));
        Assert.True(fault.Triggered);
        Assert.Equal(originalBytes, File.ReadAllBytes(scenario.FinalPath));
        Assert.Equal(old.PayloadSha256, publisher.GetPackage(app.Id)!.PayloadSha256);
        Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
    }

    [Theory]
    [InlineData("../Game.exe", "Game.exe")]
    [InlineData("README.txt", "Game.exe")]
    [InlineData("bin/Game.exe", "C:\\Game.exe")]
    [InlineData("bin/Game.exe", "Other.exe")]
    public async Task Publication_RejectsInvalidArchiveOrExecutableSelection(string archivedPath, string choice)
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var publisher = scenario.Publisher(AdminId());
        await Assert.ThrowsAnyAsync<IOException>(() => publisher.PublishAsync(app, false, scenario.Zip(archivedPath), choice));
        await scenario.AssertNotPublishedAsync(publisher);
    }

    [Fact]
    public async Task Publication_RejectsCorruptZipAndArchiveAboveEntryLimit()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var publisher = scenario.Publisher(AdminId());
        var corrupt = scenario.Zip("Game.exe");
        File.WriteAllText(corrupt, "not a zip");
        var badZip = await Assert.ThrowsAsync<PackageValidationException>(() => publisher.PublishAsync(app, false, corrupt, "Game.exe"));
        Assert.Equal(PackageValidationError.InvalidZip, badZip.Error);
        var oversized = scenario.Zip(Enumerable.Range(0, new PackageArchiveLimits().MaxEntries + 1)
            .Select(i => $"bin/{i}.exe").ToArray());
        var limit = await Assert.ThrowsAsync<PackageValidationException>(() => publisher.PublishAsync(app, false, oversized, "bin/0.exe"));
        Assert.Equal(PackageValidationError.EntryLimit, limit.Error);
        await scenario.AssertNotPublishedAsync(publisher);
    }

    [Fact]
    public async Task Publication_RejectsAnonymousUnknownAndNonAdminSessions()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var source = scenario.Zip("Game.exe");
        var user = await _dbContext.Users.FirstAsync(u => u.Role != UserRole.Admin);
        foreach (var id in new[] { Guid.Empty, Guid.NewGuid(), user.Id })
        {
            var publisher = scenario.Publisher(id);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => publisher.PublishAsync(app, false, source, "Game.exe"));
            await scenario.AssertNotPublishedAsync(publisher);
        }
    }

    [Fact]
    public async Task Publication_FileCollisionRollsBackEditsAndDoesNotDeleteOtherFile()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        var originalName = app.FullName;
        var repository = scenario.Repository(AdminId());
        app.Tags.Add(scenario.Tag("old"));
        repository.AddApp(app);
        Directory.CreateDirectory(Path.GetDirectoryName(scenario.FinalPath)!);
        File.WriteAllText(scenario.FinalPath, "Foreign file");
        app.FullName = "Must not be persisted";
        app.Tags = new() { scenario.Tag("new") };
        var publisher = new PackagePublicationService(repository, scenario.Root);

        await Assert.ThrowsAsync<IOException>(() => publisher.PublishAsync(app, true, scenario.Zip("Game.exe"), "Game.exe"));

        Assert.Equal("Foreign file", File.ReadAllText(scenario.FinalPath));
        Assert.Null(publisher.GetPackage(app.Id));
        Assert.Equal(originalName, await _dbContext.Apps.Where(a => a.Id == app.Id).Select(a => a.FullName).SingleAsync());
        Assert.Equal(new[] { scenario.Tag("old") }, await scenario.ReadTagsAsync());
        Assert.False(await _dbContext.Tags.AnyAsync(x => x.Name == scenario.Tag("new")));
        Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Publication_ResolvesCommitFailureWithoutLosingTheArchive(bool transient, bool afterCommit)
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        app.Tags.Add(scenario.Tag("new"));
        var fault = new PublicationCommitFault(scenario.FinalPath, transient, afterCommit);
        var publisher = scenario.Publisher(AdminId(), fault);
        var source = scenario.Zip("bin/Game.exe");
        if (transient || afterCommit)
        {
            await publisher.PublishAsync(app, false, source, "bin/Game.exe");
            Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
            Assert.Equal("bin/Game.exe", publisher.GetPackage(app.Id)!.EntryExePath);
            Assert.Equal(app.FullName, await _dbContext.Apps.Where(a => a.Id == app.Id).Select(a => a.FullName).SingleAsync());
            Assert.Equal(new[] { scenario.Tag("new") }, await scenario.ReadTagsAsync());
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => publisher.PublishAsync(app, false, source, "bin/Game.exe"));
            await scenario.AssertNotPublishedAsync(publisher);
            Assert.False(await _dbContext.Tags.AnyAsync(x => x.Name == scenario.Tag("new")));
        }
        Assert.True(fault.Triggered);
    }

    [Fact]
    public async Task Publication_CancellationAfterDatabaseWritesRollsEverythingBack()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        using var cts = new CancellationTokenSource();
        var app = scenario.NewApp();
        app.Tags.Add(scenario.Tag("new"));
        var publisher = scenario.Publisher(AdminId(), new CancelPublicationAfterSave(cts));
        var source = scenario.Zip("bin/Game.exe");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            publisher.PublishAsync(app, false, source, "bin/Game.exe", cts.Token));

        Assert.True(cts.IsCancellationRequested);
        await scenario.AssertNotPublishedAsync(publisher);
        Assert.False(await _dbContext.Tags.AnyAsync(x => x.Name == scenario.Tag("new")));
    }

    [Fact]
    public async Task Publication_SameAccountReloginAfterWritesCannotCommitOldSession()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var app = scenario.NewApp();
        app.Tags.Add(scenario.Tag("new"));
        var adminId = AdminId();
        PostgreSQLRepEF? repository = null;
        var relogin = new ReloginAfterPublicationSave(() =>
        {
            repository!.SetCurrentUser(null);
            repository.SetCurrentUser(adminId);
        });
        repository = scenario.Repository(adminId, relogin);
        var publisher = new PackagePublicationService(repository, scenario.Root);
        var source = scenario.Zip("bin/Game.exe");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            publisher.PublishAsync(app, false, source, "bin/Game.exe"));
        Assert.True(relogin.Triggered);
        await scenario.AssertNotPublishedAsync(publisher);
        Assert.False(await _dbContext.Tags.AnyAsync(x => x.Name == scenario.Tag("new")));
    }

    private sealed class ReloginAfterPublicationSave(Action relogin) : SaveChangesInterceptor
    {
        public bool Triggered { get; private set; }
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (!Triggered)
            {
                Triggered = true;
                relogin();
            }
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task Publication_ConcurrentWritersCannotOverwriteTheWinner()
    {
        await using var scenario = new PublicationScenario(_dbContext);
        var first = scenario.NewApp();
        var second = NewCard("Other writer");
        second.Id = first.Id;
        var adminId = AdminId();
        var firstPublisher = scenario.Publisher(adminId);
        var secondPublisher = scenario.Publisher(adminId);
        var firstZip = scenario.Zip("First.exe");
        var secondZip = scenario.Zip("Second.exe");

        var errors = await Task.WhenAll(
            Record.ExceptionAsync(() => firstPublisher.PublishAsync(first, false, firstZip, "First.exe")),
            Record.ExceptionAsync(() => secondPublisher.PublishAsync(second, false, secondZip, "Second.exe")));

        Assert.Single(errors, e => e is null);
        Assert.IsType<InvalidOperationException>(Assert.Single(errors, e => e is not null));
        var (winner, expectedEntry, zip) = errors[0] is null ? (first, "First.exe", firstZip) : (second, "Second.exe", secondZip);
        Assert.Equal(expectedEntry, firstPublisher.GetPackage(first.Id)!.EntryExePath);
        Assert.Equal(winner.FullName, await _dbContext.Apps.Where(a => a.Id == first.Id).Select(a => a.FullName).SingleAsync());
        Assert.Equal(File.ReadAllBytes(zip), File.ReadAllBytes(scenario.FinalPath));
        Assert.Equal(new[] { scenario.FinalPath }, scenario.StoredFiles());
    }

    private Guid AdminId() => _dbContext.Users.Where(u => u.Role == UserRole.Admin).Select(u => u.Id).First();

    private sealed class CancelPublicationAfterSave(CancellationTokenSource cts) : SaveChangesInterceptor
    {
        public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            cts.Cancel();
            return ValueTask.FromResult(result);
        }
    }

    private sealed class PublicationCommitFault(string finalPath, bool transient, bool afterCommit) : DbTransactionInterceptor
    {
        public bool Triggered { get; private set; }

        public override ValueTask<InterceptionResult> TransactionCommittingAsync(DbTransaction transaction,
            TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            if (!afterCommit)
                FailOnce();
            return ValueTask.FromResult(result);
        }

        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (afterCommit)
                FailOnce();
            return Task.CompletedTask;
        }

        private void FailOnce()
        {
            if (Triggered)
                return;
            Assert.True(File.Exists(finalPath));
            Triggered = true;
            if (transient)
                throw new TimeoutException("Simulated loss of commit acknowledgement.");
            throw new InvalidOperationException("Simulated commit callback failure.");
        }
    }

    private sealed class PublicationScenario(PostgreDbContext db) : IAsyncDisposable
    {
        private readonly string _suffix = Guid.NewGuid().ToString("N");
        private readonly System.Collections.Generic.List<PostgreDbContext> _sessions = new();
        private Guid _appId;
        private string Scratch => OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "hermes", "cache", "scratch")
            : Path.GetTempPath();
        private string Folder => Path.Combine(Scratch, $"publication-{_suffix}");
        public string Root => Path.Combine(Folder, "store");
        public string FinalPath => Path.Combine(Root, "Packages", $"{_appId:D}.zip");
        public string Tag(string name) => $"publication-{_suffix}-{name}";

        public App NewApp()
        {
            var app = NewCard("Publication test");
            _appId = app.Id;
            return app;
        }

        public PostgreSQLRepEF Repository(Guid userId, params IInterceptor[] interceptors)
        {
            var options = new DbContextOptionsBuilder<PostgreDbContext>()
                .UseNpgsql(Settings.Instance.ConnectionString, npgsql => npgsql.EnableRetryOnFailure())
                .AddInterceptors(interceptors).Options;
            var session = new PostgreDbContext(options);
            _sessions.Add(session);
            return new PostgreSQLRepEF(session, userId);
        }

        public PackagePublicationService Publisher(Guid userId, params IInterceptor[] interceptors) =>
            new(Repository(userId, interceptors), Root);

        public string Zip(params string[] entries)
        {
            Directory.CreateDirectory(Folder);
            var path = Path.Combine(Folder, $"{Guid.NewGuid():N}.zip");
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var entry in entries)
            {
                using var output = zip.CreateEntry(entry).Open();
                output.WriteByte(42);
            }
            return path;
        }

        public string[] StoredFiles() => Directory.Exists(Root)
            ? Directory.GetFiles(Root, "*", SearchOption.AllDirectories) : Array.Empty<string>();

        public Task<string[]> ReadTagsAsync() => (from link in db.AppTags
            join tag in db.Tags on link.TagId equals tag.Id
            where link.AppId == _appId orderby tag.Name select tag.Name).ToArrayAsync();

        public async Task AssertNotPublishedAsync(PackagePublicationService publisher)
        {
            Assert.Null(publisher.GetPackage(_appId));
            Assert.False(await db.Apps.AnyAsync(a => a.Id == _appId));
            Assert.Empty(StoredFiles());
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                foreach (var session in _sessions)
                    await session.DisposeAsync();
                await db.Purchases.Where(p => p.AppId == _appId).ExecuteDeleteAsync();
                await db.AppPackages.Where(p => p.AppId == _appId).ExecuteDeleteAsync();
                await db.Apps.Where(a => a.Id == _appId).ExecuteDeleteAsync();
                await db.Tags.Where(t => t.Name.StartsWith($"publication-{_suffix}-")).ExecuteDeleteAsync();
            }
            finally
            {
                if (Directory.Exists(Folder))
                    Directory.Delete(Folder, recursive: true);
            }
        }
    }
}
