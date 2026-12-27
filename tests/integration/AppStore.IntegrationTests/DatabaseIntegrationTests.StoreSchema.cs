using System;
using System.Linq;
using AppStore.Core.Configuration;
using AppStore.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Project.Services;
using Xunit;

namespace AppStore.IntegrationTests;

public partial class DatabaseIntegrationTests
{
    [Fact]
    public void StoreSchema_RegistrationPersistsStartingBalanceAndProfileUpdateCannotChangeIt()
    {
        using var transaction = _dbContext.Database.BeginTransaction();
        const string password = "test-password-123";
        var login = $"balance_{Guid.NewGuid():N}"[..20];
        var result = _authService.Register(login, password);
        Assert.True(result.Success);
        var user = Assert.IsType<User>(result.User);
        Assert.Equal(300m, user.Balance);
        var account = _dbContext.Users.Where(u => u.Id == user.Id);
        Assert.Equal(300m, account.Select(u => u.Balance).Single());

        account.ExecuteUpdate(setters => setters.SetProperty(u => u.Balance, 0m));
        _dbContext.ChangeTracker.Clear();
        _authService.Logout();
        var loggedIn = Assert.IsType<User>(_authService.Login(login, password));
        Assert.Equal(0m, loggedIn.Balance);
        loggedIn.Balance = 300m;
        _authService.UpdatePreferences("en", "dark");
        Assert.Equal(0m, account.Select(u => u.Balance).Single());
        Assert.Equal(0m, loggedIn.Balance);
    }

    [Fact]
    public void StoreSchema_CleanSchemaSeedsDemoBalanceOnlyOnce()
    {
        WithIsolatedCatalog(options =>
        {
            using var db = new PostgreDbContext(options);
            var repository = new PostgreSQLRepEF(db, Guid.Empty);
            var demo = Assert.IsType<User>(repository.GetUserByLogin("user"));
            Assert.Equal(UserRole.User, demo.Role);
            Assert.Equal(300m, demo.Balance);
            Assert.Equal(300m, db.Users.Where(u => u.Id == demo.Id).Select(u => u.Balance).Single());
            db.Users.Where(u => u.Id == demo.Id).ExecuteUpdate(setters => setters.SetProperty(u => u.Balance, 0m));

            using var reloaded = new PostgreDbContext(options);
            var reopened = new PostgreSQLRepEF(reloaded, Guid.Empty);
            var auth = new AuthService(reopened, new BCryptHasher(), new SHA256Hasher());
            var loggedIn = Assert.IsType<User>(auth.Login("user", "1234"));
            Assert.Equal(0m, loggedIn.Balance);
            Assert.Equal("Regular", loggedIn.FirstName);
            Assert.Single(reloaded.Users.Where(u => u.Login == "user"));
        });
    }

    [Fact]
    public void StoreSchema_UpgradeKeepsExistingUserAndLegacyLinkWithoutGrantingBalance()
    {
        WithIsolatedCatalog(options =>
        {
            using var db = new PostgreDbContext(options);
            db.GetService<IMigrator>().Migrate("20261226080456_DecimalCatalogPricing");
            var userId = Guid.NewGuid();
            const string login = "existing_user";
            const string fakeHash = "unused-in-test";
            db.Database.ExecuteSqlInterpolated($"INSERT INTO users (id, login, password_hash, role) VALUES ({userId}, {login}, {fakeHash}, 0)");
            var app = NewCard("Legacy catalog card");
            db.Apps.Add(app);
            db.UserAppLinks.Add(new UsersApps { UserId = userId, AppId = app.Id });
            db.SaveChanges();

            var repository = new PostgreSQLRepEF(db, Guid.Empty);
            Assert.Equal(0m, Assert.IsType<User>(repository.GetUserByLogin(login)).Balance);
            var link = Assert.Single(db.UserAppLinks);
            Assert.Equal((userId, app.Id), (link.UserId, link.AppId));
            Assert.Empty(db.Purchases);
        });
    }

    [Fact]
    public void StoreSchema_ResetKeepsPurchasedAndPackagedCardsWithoutDuplicatingSeed()
    {
        WithIsolatedCatalog(options =>
        {
            using var db = new PostgreDbContext(options);
            var repository = new PostgreSQLRepEF(db, Guid.Empty);
            var demo = repository.GetUserByLogin("user")!;
            var admin = repository.GetUserByLogin("admin")!;
            var seedIds = db.Apps.Select(app => app.Id).ToArray();
            var purchasedSeed = db.Apps.First(app => app.ShortName == "Figma");
            var purchasedExtra = NewCard("Purchased only");
            var packagedExtra = NewCard("Packaged only");
            var discardedExtra = NewCard("Discarded");
            purchasedSeed.ShortName = "Renamed demo card";
            purchasedSeed.IsInStock = false;
            purchasedSeed.Price = 20m;
            demo.Balance = 0m;
            db.Apps.AddRange(purchasedExtra, packagedExtra, discardedExtra);
            var free = new Purchase { UserId = demo.Id, AppId = purchasedExtra.Id, PricePaid = 0m };
            var paid = new Purchase { UserId = demo.Id, AppId = purchasedSeed.Id, PricePaid = 12.34m };
            db.Purchases.AddRange(free, paid);
            db.AppPackages.Add(NewPackage(packagedExtra.Id));
            db.UserAppLinks.Add(new UsersApps { UserId = demo.Id, AppId = purchasedSeed.Id });
            db.SaveChanges();
            Assert.Equal(DateTimeKind.Utc, paid.PurchasedAt.Kind);
            Assert.NotEqual(default, paid.PurchasedAt);

            repository.SetCurrentUser(admin.Id);
            for (var reset = 0; reset < 2; reset++)
            {
                repository.RestoreDefaults();
                Assert.Equal(seedIds.Append(purchasedExtra.Id).Append(packagedExtra.Id).Order(), db.Apps.Select(app => app.Id).ToList().Order());
                var savedCard = db.Apps.AsNoTracking().Single(app => app.Id == purchasedSeed.Id);
                Assert.Equal("Renamed demo card", savedCard.ShortName);
                Assert.Equal(20m, savedCard.Price);
                Assert.False(savedCard.IsInStock);
                Assert.False(db.Apps.AsNoTracking().Single(app => app.Id == packagedExtra.Id).IsInStock);
                Assert.Equal(0m, db.Users.Where(u => u.Id == demo.Id).Select(u => u.Balance).Single());
                var savedPurchase = db.Purchases.AsNoTracking().Single(p => p.AppId == purchasedSeed.Id);
                Assert.Equal(demo.Id, savedPurchase.UserId);
                Assert.Equal(12.34m, savedPurchase.PricePaid);
                Assert.Equal(paid.PurchasedAt, savedPurchase.PurchasedAt);
                Assert.Equal(0m, db.Purchases.AsNoTracking().Single(p => p.AppId == purchasedExtra.Id).PricePaid);
                var savedPackage = Assert.Single(db.AppPackages);
                Assert.Equal(packagedExtra.Id, savedPackage.AppId);
                Assert.Equal(1024, savedPackage.ZipSizeBytes);
                Assert.Equal(2048, savedPackage.UnpackedSizeBytes);
                Assert.Equal(new string('a', 64), savedPackage.PayloadSha256);
                Assert.Equal("bin/Demo.exe", savedPackage.EntryExePath);
                Assert.Single(db.UserAppLinks.Where(link => link.AppId == purchasedSeed.Id));
            }
        });
    }

    [Fact]
    public void StoreSchema_PostgresRejectsInvalidMoneySizesDuplicatesAndProtectedDeletes()
    {
        WithIsolatedCatalog(options =>
        {
            using var db = new PostgreDbContext(options);
            var repository = new PostgreSQLRepEF(db, Guid.Empty);
            var userId = repository.GetUserByLogin("user")!.Id;
            var app = db.Apps.First(a => a.ShortName == "Figma");
            var packageOnly = NewCard("Only metadata");
            db.Apps.Add(packageOnly);
            db.Purchases.Add(new Purchase { UserId = userId, AppId = app.Id, PricePaid = 1.25m });
            db.AppPackages.Add(NewPackage(packageOnly.Id));
            db.SaveChanges();

            void Reject(string expectedSqlState, FormattableString sql) =>
                Assert.Equal(expectedSqlState, Assert.Throws<PostgresException>(() => db.Database.ExecuteSqlInterpolated(sql)).SqlState);

            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE users SET balance = -0.01 WHERE id = {userId}");
            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE users SET balance = 'NaN'::numeric WHERE id = {userId}");
            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE purchases SET price_paid = -0.01 WHERE app_id = {app.Id}");
            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE purchases SET price_paid = 'NaN'::numeric WHERE app_id = {app.Id}");
            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE app_packages SET zip_size_bytes = 0 WHERE app_id = {packageOnly.Id}");
            Reject(PostgresErrorCodes.CheckViolation, $"UPDATE app_packages SET unpacked_size_bytes = -1 WHERE app_id = {packageOnly.Id}");
            Reject(PostgresErrorCodes.UniqueViolation, $"INSERT INTO purchases (user_id, app_id, price_paid) VALUES ({userId}, {app.Id}, 1.25)");
            Reject(PostgresErrorCodes.UniqueViolation, $"INSERT INTO app_packages SELECT * FROM app_packages WHERE app_id = {packageOnly.Id}");
            Reject(PostgresErrorCodes.ForeignKeyViolation, $"DELETE FROM users WHERE id = {userId}");
            Reject(PostgresErrorCodes.ForeignKeyViolation, $"DELETE FROM apps WHERE id = {app.Id}");
            Reject(PostgresErrorCodes.ForeignKeyViolation, $"DELETE FROM apps WHERE id = {packageOnly.Id}");
        });
    }

    [Fact]
    public void RatingMigration_ClearsFakeDefaultsButPreservesActualVotes()
    {
        WithIsolatedCatalog(options =>
        {
            using var db = new PostgreDbContext(options);
            var repository = new PostgreSQLRepEF(db, Guid.Empty);
            var migrator = db.GetService<IMigrator>();
            migrator.Migrate("20261226082151_AddWalletPurchasesAndAppPackages");
            var noVotes = db.Apps.First(a => a.ShortName == "Figma");
            var withVote = db.Apps.First(a => a.ShortName == "Slack");
            noVotes.Rating = 4.8;
            noVotes.RatingCount = 125430;
            withVote.Rating = 5;
            withVote.RatingCount = 1;
            var user = repository.GetUserByLogin("user")!;
            db.AppRatings.Add(new AppRating
            {
                AppId = withVote.Id, UserId = user.Id, Value = 5, RatedAt = DateTime.Now,
            });
            db.SaveChanges();
            db.ChangeTracker.Clear();

            migrator.Migrate();

            var unrated = db.Apps.Single(a => a.Id == noVotes.Id);
            var rated = db.Apps.Single(a => a.Id == withVote.Id);
            Assert.Equal(0, unrated.Rating);
            Assert.Equal(0, unrated.RatingCount);
            Assert.Equal(5, rated.Rating);
            Assert.Equal(1, rated.RatingCount);
            Assert.Single(db.AppRatings.Where(r => r.AppId == withVote.Id));
        });
    }

    private static App NewCard(string name) => new()
    {
        ShortName = name, FullName = name, IsInStock = false,
        ReleaseDate = new DateTime(2026, 1, 1),
    };

    private static AppPackage NewPackage(Guid appId) => new()
    {
        AppId = appId, ZipSizeBytes = 1024, UnpackedSizeBytes = 2048,
        PayloadSha256 = new string('a', 64), EntryExePath = "bin/Demo.exe",
    };

    private static void WithIsolatedCatalog(Action<DbContextOptions<PostgreDbContext>> test)
    {
        var connection = new NpgsqlConnectionStringBuilder(Settings.Instance.ConnectionString);
        Assert.Equal("appstore_test", connection.Database);
        var schema = $"mvp2_{Guid.NewGuid():N}";
        using var control = new NpgsqlConnection(connection.ConnectionString);
        control.Open();
        using var create = new NpgsqlCommand($"CREATE SCHEMA {schema}", control);
        create.ExecuteNonQuery();
        try
        {
            connection.SearchPath = schema;
            connection.Pooling = false;
            var options = new DbContextOptionsBuilder<PostgreDbContext>()
                .UseNpgsql(connection.ConnectionString, npgsql => npgsql.MigrationsHistoryTable("__EFMigrationsHistory", schema))
                .Options;
            test(options);
        }
        finally
        {
            using var cleanup = new NpgsqlCommand($"DROP SCHEMA {schema} CASCADE", control);
            cleanup.ExecuteNonQuery();
        }
    }
}
