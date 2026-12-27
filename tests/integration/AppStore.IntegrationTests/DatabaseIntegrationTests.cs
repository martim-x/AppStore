using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using AppStore.Core.Data;
using AppStore.Core.Configuration;
using Project.Services;
using Xunit;
using FluentAssertions;

namespace AppStore.IntegrationTests
{
    public partial class DatabaseIntegrationTests : IDisposable
    {
        private readonly PostgreSQLRepEF _repository;
        private readonly IAuthService _authService;
        private readonly PostgreDbContext _dbContext;

        public DatabaseIntegrationTests()
        {
            // Локальные значения по умолчанию. В CI они перекрываются
            // переменными окружения от service container
            // (DB_HOST=postgres, DB_PORT_FROM=5432, DB_NAME=appstore_test,
            //  DB_ADMIN=postgres, DB_ADMIN_PASS задан в CI) — тесты используют
            // ровно те ключи, поэтому здесь проверяется «уже задано?».
            // Файл .env из корня репозитория тестовому проекту недоступен:
            // он ищется относительно bin-папки проекта, а не репозитория.
            var defaults = new Dictionary<string, string>
            {
                ["DB_HOST"] = "localhost",
                ["DB_PORT_FROM"] = "5433",
                // Восстановление заменяет каталог и удаляет установки и оценки.
                ["DB_NAME"] = "appstore_test",
                ["DB_ADMIN"] = "postgres",

            };

            foreach (var kvp in defaults)
            {
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(kvp.Key)))
                    Environment.SetEnvironmentVariable(kvp.Key, kvp.Value);
            }

            // Пароль тестовой роли передаётся явно и не хранится в исходниках.
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DB_ADMIN_PASS")))
                throw new InvalidOperationException("Set DB_ADMIN_PASS for the isolated PostgreSQL test server.");

            // Проверяем назначение до создания БД, миграций и заполнения каталога.
            var settings = Settings.Instance;
            Assert.Equal("appstore_test", settings.DbName);
            EnsureTestDatabaseExists(settings.DbName);

            // Тесты с явной транзакцией используют один контекст без автоматических повторов.
            var options = new DbContextOptionsBuilder<PostgreDbContext>()
                .UseNpgsql(settings.ConnectionString)
                .Options;
            _dbContext = new PostgreDbContext(options);
            _repository = new PostgreSQLRepEF(_dbContext, Guid.Empty);
            _authService = new AuthService(_repository, new BCryptHasher(), new SHA256Hasher());
        }

        public void Dispose() => _dbContext.Dispose();

        /// <summary>
        /// Создать тестовую БД, если её ещё нет: миграции применяются позже,
        /// а подключение к несуществующей базе падает на открытии соединения.
        /// </summary>
        private static void EnsureTestDatabaseExists(string database)
        {
            var adminBuilder = new NpgsqlConnectionStringBuilder(Settings.Instance.ConnectionString)
            {
                Database = "postgres"
            };

            using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
            connection.Open();

            using (var exists = new NpgsqlCommand(
                "select 1 from pg_database where datname = @name", connection))
            {
                exists.Parameters.AddWithValue("name", database);
                if (exists.ExecuteScalar() != null)
                    return;
            }

            using var create = new NpgsqlCommand(
                $"create database \"{database}\"", connection);
            create.ExecuteNonQuery();
        }

        [Fact]
        public void CleanCatalog_SeedsBothAccountsAndAllCategories()
        {
            WithIsolatedCatalog(options =>
            {
                using var db = new PostgreDbContext(options);
                var repository = new PostgreSQLRepEF(db, Guid.Empty);
                var users = repository.GetAllUsers();
                users.Should().Contain(u => u.Login == "admin" && u.Role == UserRole.Admin);
                users.Should().Contain(u => u.Login == "user" && u.Role == UserRole.User);

                var apps = repository.GetAllApps();
                apps.Should().HaveCount(25);
                var categories = apps.GroupBy(app => app.Category).ToList();
                categories.Should().HaveCount(10);
                foreach (var category in categories)
                {
                    category.Key.Should().NotBeNullOrWhiteSpace();
                    category.Count().Should().BeInRange(1, 4);
                }
            });
        }

        [Fact]
        public void AuthService_CanLoginAdmin()
        {
            // Seed password for admin is "admin"
            var user = _authService.Login("admin", "admin");
            user.Should().NotBeNull();
            user!.Login.Should().Be("admin");
            _authService.IsAdmin.Should().BeTrue();
        }

        [Fact]
        public void AuthService_CanLoginUser()
        {
            // Seed password for user is "1234"
            var user = _authService.Login("user", "1234");
            user.Should().NotBeNull();
            user!.Login.Should().Be("user");
            _authService.IsAdmin.Should().BeFalse();
        }

        [Fact]
        public void AuthService_InvalidCredentials_ReturnsNull()
        {
            var user = _authService.Login("admin", "wrongpassword");
            user.Should().BeNull();
        }

        [Fact]
        public void Repository_CanAddAndRetrieveApp()
        {
            var newApp = new App
            {
                ShortName = "TestApp",
                FullName = "Test Application",
                Description = "A test app",
                Developer = "TestDev",
                Category = "Testing",
                Rating = 4.5,
                RatingCount = 100,
                Price = 0,
                Version = "1.0.0",
                SizeMB = 50,
                Country = "US",
                AgeRating = "4+",
                Color = "#00FF00",
                IsFeatured = false,
                IsInStock = true,
                DiscountPercent = null,
                ReleaseDate = DateTime.Now,
                Tags = new List<string> { "test", "integration" }
            };

            _repository.AddApp(newApp);

            try
            {
                var retrieved = _repository.GetAppById(newApp.Id);
                retrieved.Should().NotBeNull();
                retrieved!.ShortName.Should().Be("TestApp");
                retrieved.FullName.Should().Be("Test Application");
            }
            finally
            {
                // Тестовое приложение не должно оставаться в каталоге.
                _repository.DeleteApp(newApp.Id);
            }
        }

        [Fact]
        public void Repository_CanUpdateApp()
        {
            var apps = _repository.GetAllApps();
            var app = apps.First();
            var originalName = app.FullName;
            app.FullName = "Updated Name";

            try
            {
                _repository.UpdateApp(app);

                var retrieved = _repository.GetAppById(app.Id);
                retrieved.Should().NotBeNull();
                retrieved!.FullName.Should().Be("Updated Name");
                retrieved.FullName.Should().NotBe(originalName);
            }
            finally
            {
                // Возвращаем каталог в исходное состояние: тест не должен
                // оставлять переименованное приложение в рабочей БД.
                app.FullName = originalName;
                _repository.UpdateApp(app);
            }
        }

        [Fact]
        public void Repository_CanDeleteApp()
        {
            var newApp = new App
            {
                ShortName = "ToDelete",
                FullName = "To Delete App",
                Description = "Will be deleted",
                Developer = "TestDev",
                Category = "Testing",
                Rating = 4.0,
                RatingCount = 10,
                Price = 10,
                Version = "1.0",
                SizeMB = 10,
                Country = "US",
                AgeRating = "4+",
                Color = "#FF0000",
                IsFeatured = false,
                IsInStock = true,
                DiscountPercent = null,
                ReleaseDate = DateTime.Now,
                Tags = new List<string> { "delete" }
            };

            _repository.AddApp(newApp);
            var id = newApp.Id;

            _repository.DeleteApp(id);

            var retrieved = _repository.GetAppById(id);
            retrieved.Should().BeNull();
        }

        [Fact]
        public void Repository_CanDownloadAndUninstallApp()
        {
            var user = _repository.GetUserByLogin("user")!;
            _repository.SetCurrentUser(user.Id);
            var app = _repository.GetAllApps().First();

            _repository.DownloadApp(app.Id);
            var downloaded = _repository.GetAppById(app.Id);
            downloaded.Should().NotBeNull();
            downloaded!.IsDownloaded.Should().BeTrue();
            downloaded.DownloadCount.Should().BeGreaterThan(0);

            _repository.UninstallApp(app.Id);
            var uninstalled = _repository.GetAppById(app.Id);
            uninstalled.Should().NotBeNull();
            uninstalled!.IsDownloaded.Should().BeFalse();
        }

        [Fact]
        public void RestoreDefaults_AdminReplacesAppsAndPreservesProfile()
        {
            WithIsolatedCatalog(options =>
            {
                using var db = new PostgreDbContext(options);
                var repository = new PostgreSQLRepEF(db, Guid.Empty);
                var admin = repository.GetAllUsers().First(u => u.Role == UserRole.Admin);
                repository.SetCurrentUser(admin.Id);
                var client = new User { Login = $"keep_{Guid.NewGuid():N}", FirstName = "Мария" };
                repository.AddUser(client);
                var profileId = client.ProfileId;
                var before = db.Users.Select(u => u.Id).ToList();
                var app = new App { ShortName = "Extra", FullName = "Extra", ReleaseDate = DateTime.Now };
                repository.AddApp(app);
                repository.DownloadApp(app.Id);
                repository.RateApp(app.Id, 4);
                repository.RestoreDefaults();

                db.ChangeTracker.Clear();
                db.Apps.Count().Should().Be(25);
                db.Apps.Any(a => a.Id == app.Id).Should().BeFalse();
                db.AppRatings.Any().Should().BeFalse();
                db.UserAppLinks.Any().Should().BeFalse();
                db.Users.Select(u => u.Id).ToList().Should().BeEquivalentTo(before);
                var saved = repository.GetUserByLogin(client.Login)!;
                saved.Id.Should().Be(client.Id);
                saved.ProfileId.Should().Be(profileId);
                saved.FirstName.Should().Be("Мария");
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RestoreDefaults_RejectsGuestAndClient(bool signedIn)
        {
            var client = _repository.GetAllUsers().First(u => u.Role == UserRole.User);
            _repository.SetCurrentUser(signedIn ? client.Id : null);
            var ids = _dbContext.Apps.Select(a => a.Id).ToList();
            Assert.Throws<UnauthorizedAccessException>(() => _repository.RestoreDefaults());
            _dbContext.Apps.Select(a => a.Id).ToList().Should().BeEquivalentTo(ids);
        }

        [Fact]
        public void AdoRepository_RestoreDefaults_RequiresAdminAndKeepsUsers()
        {
            EnsureAdoTestEnvironment();
            var ado = new PostgreSQLRepADO();
            var users = ado.GetAllUsers();
            ado.SetCurrentUser(users.First(u => u.Role == UserRole.User).Id);
            Assert.Throws<UnauthorizedAccessException>(() => ado.RestoreDefaults());
            ado.SetCurrentUser(users.First(u => u.Role == UserRole.Admin).Id);
            ado.RestoreDefaults();
            ado.GetAllApps().Should().HaveCount(25);
            ado.GetAllUsers().Select(u => u.Id).Should().BeEquivalentTo(users.Select(u => u.Id));
        }

        // ── QA-001: оценки и регистрация ─────────────────────────────────────

        [Fact]
        public void RateApp_NewRating_PersistsAndUpdatesAggregate()
        {
            var user = _authService.Login("user", "1234")!;
            user.Should().NotBeNull();

            var app = new App
            {
                ShortName = "Rated",
                FullName = "Rated App",
                Description = "Rating target",
                Developer = "Test",
                Category = "Test",
                Rating = 0,
                RatingCount = 0,
                Price = 0,
                Version = "1.0",
                SizeMB = 1,
                Country = "US",
                AgeRating = "4+",
                Color = "#FF0000",
                IsInStock = true,
                ReleaseDate = DateTime.Now,
                Tags = new List<string> { "test" },
            };
            _repository.AddApp(app);

            try
            {
                _repository.RateApp(app.Id, 4);

                _repository.GetUserRating(app.Id).Should().Be(4);
                var stored = _repository.GetAppById(app.Id)!;
                stored.Rating.Should().Be(4.0);
                stored.RatingCount.Should().Be(1);
            }
            finally
            {
                _repository.DeleteApp(app.Id);
            }
        }

        [Fact]
        public void RateApp_SecondRating_ReplacesValueAndKeepsCount()
        {
            var user = _authService.Login("user", "1234")!;
            user.Should().NotBeNull();

            var app = new App
            {
                ShortName = "Rerated",
                FullName = "Rerated App",
                Description = "Rating target",
                Developer = "Test",
                Category = "Test",
                Rating = 0,
                RatingCount = 0,
                Price = 0,
                Version = "1.0",
                SizeMB = 1,
                Country = "US",
                AgeRating = "4+",
                Color = "#FF0000",
                IsInStock = true,
                ReleaseDate = DateTime.Now,
                Tags = new List<string> { "test" },
            };
            _repository.AddApp(app);

            try
            {
                _repository.RateApp(app.Id, 5);
                _repository.RateApp(app.Id, 2);

                _repository.GetUserRating(app.Id).Should().Be(2);
                var stored = _repository.GetAppById(app.Id)!;
                stored.Rating.Should().Be(2.0);
                stored.RatingCount.Should().Be(1);
            }
            finally
            {
                _repository.DeleteApp(app.Id);
            }
        }

        [Fact]
        public void RateApp_Unauthenticated_Throws()
        {
            _repository.SetCurrentUser(null);
            var app = _repository.GetAllApps().First();

            Action act = () => _repository.RateApp(app.Id, 5);

            act.Should().Throw<InvalidOperationException>();
        }

        [Fact]
        public void Register_NewUser_CanLoginAndHasIsolatedProfile()
        {
            var login = "reg_" + Guid.NewGuid().ToString("N")[..8];

            var result = _authService.Register(login, "secret123");

            result.Success.Should().BeTrue();
            result.User!.Role.Should().Be(UserRole.User);

            _authService.Logout();
            var loggedIn = _authService.Login(login, "secret123");

            loggedIn.Should().NotBeNull();
            loggedIn!.Login.Should().Be(login);
            loggedIn.FirstName.Should().BeNull();
        }

        [Fact]
        public void RegisteredUser_SeesNoForeignInstalledApps()
        {
            var login = "iso_" + Guid.NewGuid().ToString("N")[..8];
            var result = _authService.Register(login, "secret123");
            result.Success.Should().BeTrue();

            var apps = _repository.GetAllApps();

            apps.Should().NotBeEmpty();
            apps.Should().OnlyContain(a => !a.IsDownloaded);
        }

        // ── Локализация описаний RU/EN: ADO-репозиторий ─────────────────────

        /// <summary>
        /// PostgreSQLRepADO читает .env (AppContext.BaseDirectory или CWD),
        /// а не переменные окружения — в тестовом bin .env нет, и ADO падает
        /// на fallback-хосте 0.0.0.0. Создаём .env на том же тестовом сервере.
        ///
        /// Схема ADO отличается от EF-схемы (apps.country_id, apps.logo —
        /// только в DDL ADO), поэтому ADO-тесты идут в отдельную БД
        /// appstore_test_ado: это же проверяет путь «свежая БД + DDL ADO»
        /// с колонкой description_en.
        /// </summary>
        private const string AdoTestDbName = "appstore_test_ado";

        private static void EnsureAdoTestEnvironment()
        {
            var settings = Settings.Instance;
            var envPath = Path.Combine(AppContext.BaseDirectory, ".env");
            File.WriteAllLines(
                envPath,
                new[]
                {
                    $"DB_HOST={settings.DbHost}",
                    $"DB_PORT_FROM={settings.DbPort}",
                    $"DB_NAME={AdoTestDbName}",
                    $"DB_ADMIN={settings.DbUser}",
                    $"DB_ADMIN_PASS={settings.DbPassword}",
                });

            EnsureTestDatabaseExists(AdoTestDbName);
        }

        /// <summary>
        /// ADO-репозиторий должен сохранять и читать description_en
        /// (SELECT/INSERT/UPDATE/reader/параметры) без потери русского текста.
        /// </summary>
        [Fact]
        public void AdoRepository_DescriptionEn_RoundTripsThroughCrud()
        {
            EnsureAdoTestEnvironment();
            var ado = new PostgreSQLRepADO();

            var app = new App
            {
                ShortName = "LocTest",
                FullName = "Localization Test App",
                Description = "Русское описание",
                DescriptionEn = "English description",
                Developer = "TestDev",
                Category = "Testing",
                Rating = 4.0,
                RatingCount = 10,
                Price = 0,
                Version = "1.0",
                SizeMB = 10,
                Country = "US",
                AgeRating = "4+",
                Color = "#00FF00",
                IsFeatured = false,
                IsInStock = true,
                DiscountPercent = null,
                ReleaseDate = DateTime.Now,
                Tags = new List<string> { "test" },
            };

            ado.AddApp(app);

            try
            {
                var read = ado.GetAppById(app.Id);
                read.Should().NotBeNull();
                read!.Description.Should().Be("Русское описание");
                read.DescriptionEn.Should().Be("English description");

                // NULL в description_en: fallback на Description.
                read.DescriptionEn = null;
                ado.UpdateApp(read);

                var read2 = ado.GetAppById(app.Id);
                read2.Should().NotBeNull();
                read2!.DescriptionEn.Should().BeNull();
                read2.GetDescriptionByLang("en").Should().Be("Русское описание");
            }
            finally
            {
                ado.DeleteApp(app.Id);
            }
        }

        [Fact]
        public void AdoRepository_SeedApps_HaveBothLanguageDescriptions()
        {
            EnsureAdoTestEnvironment();
            var ado = new PostgreSQLRepADO();
            var apps = ado.GetAllApps();

            apps.Should().HaveCountGreaterOrEqualTo(25);

            foreach (var app in apps.Where(a => a.FullName.Contains("Figma") ||
                                                a.FullName.Contains("Telegram") ||
                                                a.FullName.Contains("Visual Studio Code")))
            {
                app.Description.Should().NotBeNullOrWhiteSpace();
                app.DescriptionEn.Should().NotBeNullOrWhiteSpace();
            }
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void AdoRepository_UpgradesOnlyLegacyPricingColumnsWithoutLosingValues(bool legacyPrice, bool legacyDiscount)
        {
            using var connection = OpenAdoPricingTestConnection();
            using var transaction = connection.BeginTransaction();
            PrepareAdoPricingSchema(transaction, legacyPrice, legacyDiscount);

            using var storage = new NpgsqlCommand("select pg_relation_filenode('apps'::regclass)", connection, transaction);
            object? upgradedStorage = null;
            for (var initialization = 0; initialization < 2; initialization++)
            {
                InitializeAdoSchema(transaction);
                var currentStorage = storage.ExecuteScalar();
                Assert.NotNull(currentStorage);
                if (initialization == 0) upgradedStorage = currentStorage;
                else Assert.Equal(upgradedStorage, currentStorage);

                using var types = new NpgsqlCommand("""
                    select format_type(atttypid, atttypmod)
                    from pg_attribute
                    where attrelid = 'apps'::regclass and attname in ('price', 'discount_percent', 'rating')
                    order by attname
                    """, connection, transaction);
                using (var reader = types.ExecuteReader())
                {
                    var actual = new List<string>();
                    while (reader.Read()) actual.Add(reader.GetString(0));
                    Assert.Equal(new[] { "numeric", "numeric(12,2)", "double precision" }, actual);
                }

                using var checks = new NpgsqlCommand("""
                    select count(*) from pg_constraint where conrelid = 'apps'::regclass
                        and contype = 'c' and convalidated and conname in ('ck_apps_price', 'ck_apps_discount_percent')
                    """, connection, transaction);
                Assert.Equal(2L, checks.ExecuteScalar());

                using var values = new NpgsqlCommand("select price, discount_percent from apps order by id", connection, transaction);
                using var rows = values.ExecuteReader();
                Assert.True(rows.Read());
                Assert.Equal(9999999999.99m, rows.GetDecimal(0));
                Assert.Equal(legacyDiscount ? 12.345678901234567m : 12.345678901234567890123456789m, rows.GetDecimal(1));
                Assert.True(rows.Read());
                Assert.Equal(0m, rows.GetDecimal(0));
                Assert.True(rows.IsDBNull(1));
                Assert.False(rows.Read());
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AdoRepository_RejectsInvalidLegacyPricingWithoutPartiallyUpgradingColumns(bool invalidPrice)
        {
            using var connection = OpenAdoPricingTestConnection();
            using var transaction = connection.BeginTransaction();
            PrepareAdoPricingSchema(transaction, legacyPrice: true, legacyDiscount: true);
            using var invalid = new NpgsqlCommand(invalidPrice
                ? "update apps set price = 1.001 where price > 0"
                : "update apps set discount_percent = 100 where price > 0", connection, transaction);
            invalid.ExecuteNonQuery();
            transaction.Save("before_upgrade");

            var failure = Assert.Throws<TargetInvocationException>(() => InitializeAdoSchema(transaction));
            var error = Assert.IsType<PostgresException>(failure.InnerException);
            Assert.Equal(PostgresErrorCodes.CheckViolation, error.SqlState);
            transaction.Rollback("before_upgrade");

            using var original = new NpgsqlCommand("""
                select pg_typeof(price)::text, pg_typeof(discount_percent)::text, price::text, discount_percent::text
                from apps where price > 0
                """, connection, transaction);
            using var row = original.ExecuteReader();
            Assert.True(row.Read());
            Assert.Equal("double precision", row.GetString(0));
            Assert.Equal("double precision", row.GetString(1));
            Assert.Equal(invalidPrice ? "1.001" : "9999999999.99", row.GetString(2));
            Assert.Equal(invalidPrice ? "12.345678901234567" : "100", row.GetString(3));
        }

        private static NpgsqlConnection OpenAdoPricingTestConnection()
        {
            EnsureAdoTestEnvironment();
            var settings = new NpgsqlConnectionStringBuilder(Settings.Instance.ConnectionString) { Database = AdoTestDbName };
            var connection = new NpgsqlConnection(settings.ConnectionString);
            connection.Open();
            return connection;
        }

        private static void InitializeAdoSchema(NpgsqlTransaction transaction) =>
            typeof(PostgreSQLRepADO).GetMethod("InitializeSchema", BindingFlags.NonPublic | BindingFlags.Static)!
                .Invoke(null, new object?[] { transaction.Connection, transaction });

        private static void PrepareAdoPricingSchema(NpgsqlTransaction transaction, bool legacyPrice, bool legacyDiscount)
        {
            void Execute(string sql)
            {
                using var command = new NpgsqlCommand(sql, transaction.Connection, transaction);
                command.ExecuteNonQuery();
            }

            // Fixtures and schema changes are private to this transaction and roll back together.
            var schema = $"ado_pricing_{Guid.NewGuid():N}";
            Execute($"create schema {schema}; set local search_path to {schema};");
            InitializeAdoSchema(transaction);
            if (legacyPrice)
                Execute("alter table apps drop constraint ck_apps_price, alter column price type double precision;");
            if (legacyDiscount)
                Execute("alter table apps drop constraint ck_apps_discount_percent, alter column discount_percent type double precision;");
            Execute($"""
                insert into apps (id, short_name, full_name, description, rating, rating_count, price, version,
                                  size_mb, color, is_featured, is_in_stock, download_count, release_date, discount_percent)
                values ('00000000-0000-0000-0000-000000000001', 'Paid', 'Paid', '', 0, 0, 9999999999.99, '1.0',
                        1, '#000000', false, true, 0, timestamp '2026-01-01',
                        {(legacyDiscount ? "12.345678901234567" : "12.345678901234567890123456789")}),
                       ('00000000-0000-0000-0000-000000000002', 'Free', 'Free', '', 0, 0, 0, '1.0',
                        1, '#000000', false, true, 0, timestamp '2026-01-01', null);
                """);
        }
    }
}