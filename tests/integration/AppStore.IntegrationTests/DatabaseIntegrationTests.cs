using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using AppStore.Core.Data;
using AppStore.Core.Configuration;
using Project.Services;
using Xunit;
using FluentAssertions;

namespace AppStore.IntegrationTests
{
    public class DatabaseIntegrationTests : IAsyncLifetime
    {
        private readonly IServiceProvider _services;
        private PostgreSQLRepEF _repository;
        private IAuthService _authService;
        private PostgreDbContext _dbContext;

        public DatabaseIntegrationTests()
        {
            // Локальные значения по умолчанию. В CI они перекрываются
            // переменными окружения от service container
            // (DB_HOST=postgres, DB_PORT_FROM=5432, DB_NAME=appstore_test,
            //  DB_ADMIN=postgres, DB_ADMIN_PASS=postgres) — тесты используют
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
                ["DB_ADMIN_PASS"] = "changeme"
            };

            foreach (var kvp in defaults)
            {
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable(kvp.Key)))
                    Environment.SetEnvironmentVariable(kvp.Key, kvp.Value);
            }

            // Environment variables are set by CI service container
            // DB_HOST=postgres, DB_PORT_FROM=5432, DB_NAME=appstore_test, etc.

            // Force Settings to reload from environment
            var loadMethod = typeof(Settings).GetMethod("LoadFromEnvironment", BindingFlags.NonPublic | BindingFlags.Instance);
            loadMethod?.Invoke(Settings.Instance, null);

            // Тестовая БД создаётся автоматически: работа идёт в отдельной базе,
            // чтобы RestoreDefaults не стирал демо-данные рабочего стенда.
            EnsureTestDatabaseExists();

            // Build DI container for core services only
            var services = new ServiceCollection();
            services.AddSingleton(_ => Settings.Instance);
            services.AddSingleton<IPasswordHasher, BCryptHasher>();
            services.AddSingleton<SHA256Hasher>();
            services.AddScoped<IRepository, PostgreSQLRepEF>();
            services.AddScoped<PostgreSQLRepEF>();
            services.AddSingleton<IUndoRedoService, UndoRedoService>();
            services.AddScoped<IAuthService, AuthService>();

            _services = services.BuildServiceProvider();

            var connectionString = Settings.Instance.ConnectionString;

            var options = new DbContextOptionsBuilder<PostgreDbContext>()
                .UseNpgsql(connectionString)
                .Options;

            _dbContext = new PostgreDbContext(options);
            _repository = _services.GetRequiredService<PostgreSQLRepEF>();

            // Replace the internal DbContext
            var repoField = typeof(PostgreSQLRepEF).GetField("_db", BindingFlags.NonPublic | BindingFlags.Instance);
            repoField?.SetValue(_repository, _dbContext);

            _authService = new AuthService(_repository, new BCryptHasher(), new SHA256Hasher());
        }

        public async Task InitializeAsync()
        {
            // Ensure database is created and migrations applied
            await _dbContext.Database.EnsureCreatedAsync();
        }

        public async Task DisposeAsync()
        {
            await _dbContext.DisposeAsync();
        }

        /// <summary>
        /// Создать тестовую БД, если её ещё нет: миграции применяются позже,
        /// а подключение к несуществующей базе падает на открытии соединения.
        /// </summary>
        private static void EnsureTestDatabaseExists()
        {
            var settings = Settings.Instance;
            var adminBuilder = new NpgsqlConnectionStringBuilder(settings.ConnectionString)
            {
                Database = "postgres"
            };

            using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
            connection.Open();

            using (var exists = new NpgsqlCommand(
                "select 1 from pg_database where datname = @name", connection))
            {
                exists.Parameters.AddWithValue("name", settings.DbName);
                if (exists.ExecuteScalar() != null)
                    return;
            }

            using var create = new NpgsqlCommand(
                $"create database \"{settings.DbName}\"", connection);
            create.ExecuteNonQuery();
        }

        [Fact]
        public void Database_CanConnectAndSeed()
        {
            var users = _repository.GetAllUsers();
            users.Should().NotBeEmpty();
            users.Should().Contain(u => u.Login == "admin");
            users.Should().Contain(u => u.Login == "user");
        }

        [Fact]
        public void Apps_AreSeeded()
        {
            var apps = _repository.GetAllApps();
            apps.Should().NotBeEmpty();
            apps.Should().HaveCountGreaterOrEqualTo(10);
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
            // Use an existing user from seed data
            var userId = Guid.Parse("414603a5-19f8-4920-8d61-1fb8384acfb6"); // user
            var repoWithUser = new PostgreSQLRepEF(userId);
            var repoField = typeof(PostgreSQLRepEF).GetField("_db", BindingFlags.NonPublic | BindingFlags.Instance);
            repoField?.SetValue(repoWithUser, _dbContext);

            var apps = repoWithUser.GetAllApps();
            var app = apps.First();

            repoWithUser.DownloadApp(app.Id);
            var downloaded = repoWithUser.GetAppById(app.Id);
            downloaded.Should().NotBeNull();
            downloaded!.IsDownloaded.Should().BeTrue();
            downloaded.DownloadCount.Should().BeGreaterThan(0);

            repoWithUser.UninstallApp(app.Id);
            var uninstalled = repoWithUser.GetAppById(app.Id);
            uninstalled.Should().NotBeNull();
            uninstalled!.IsDownloaded.Should().BeFalse();
        }

        [Fact]
        public void RestoreDefaults_AdminReplacesAppsAndPreservesProfile()
        {
            var admin = _repository.GetAllUsers().First(u => u.Role == UserRole.Admin);
            _repository.SetCurrentUser(admin.Id);
            var client = new User { Login = $"keep_{Guid.NewGuid():N}", FirstName = "Мария" };
            _repository.AddUser(client);
            var profileId = client.ProfileId;
            try
            {
                var before = _dbContext.Users.Select(u => u.Id).ToList();
                var app = new App { ShortName = "Extra", FullName = "Extra", ReleaseDate = DateTime.Now };
                _repository.AddApp(app);
                _repository.DownloadApp(app.Id);
                _repository.RateApp(app.Id, 4);
                _repository.RestoreDefaults();

                _dbContext.ChangeTracker.Clear();
                _dbContext.Apps.Count().Should().Be(12);
                _dbContext.Apps.Any(a => a.Id == app.Id).Should().BeFalse();
                _dbContext.AppRatings.Any().Should().BeFalse();
                _dbContext.UserAppLinks.Any().Should().BeFalse();
                _dbContext.Users.Select(u => u.Id).ToList().Should().BeEquivalentTo(before);
                var saved = _repository.GetUserByLogin(client.Login)!;
                saved.Id.Should().Be(client.Id);
                saved.ProfileId.Should().Be(profileId);
                saved.FirstName.Should().Be("Мария");
            }
            finally
            {
                _dbContext.Users.Where(u => u.Id == client.Id).ExecuteDelete();
            }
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
            ado.GetAllApps().Should().HaveCount(12);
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
        /// на fallback-хосте 0.0.0.0. Создаём .env с тестовыми значениями.
        ///
        /// Схема ADO отличается от EF-схемы (apps.country_id, apps.logo —
        /// только в DDL ADO), поэтому ADO-тесты идут в отдельную БД
        /// appstore_test_ado: это же проверяет путь «свежая БД + DDL ADO»
        /// с колонкой description_en.
        /// </summary>
        private const string AdoTestDbName = "appstore_test_ado";

        private static void EnsureAdoTestEnvironment()
        {
            var envPath = Path.Combine(AppContext.BaseDirectory, ".env");
            File.WriteAllLines(
                envPath,
                new[]
                {
                    "DB_HOST=localhost",
                    "DB_PORT_FROM=5433",
                    $"DB_NAME={AdoTestDbName}",
                    "DB_ADMIN=postgres",
                    "DB_ADMIN_PASS=changeme",
                });

            var adminBuilder = new NpgsqlConnectionStringBuilder(
                Settings.Instance.ConnectionString)
            {
                Database = "postgres",
            };

            using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
            connection.Open();

            using (var exists = new NpgsqlCommand(
                "select 1 from pg_database where datname = @name", connection))
            {
                exists.Parameters.AddWithValue("name", AdoTestDbName);
                if (exists.ExecuteScalar() != null)
                    return;
            }

            using var create = new NpgsqlCommand(
                $"create database \"{AdoTestDbName}\"", connection);
            create.ExecuteNonQuery();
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

            apps.Should().HaveCountGreaterOrEqualTo(12);

            foreach (var app in apps.Where(a => a.FullName.Contains("Figma") ||
                                                a.FullName.Contains("Telegram") ||
                                                a.FullName.Contains("Visual Studio Code")))
            {
                app.Description.Should().NotBeNullOrWhiteSpace();
                app.DescriptionEn.Should().NotBeNullOrWhiteSpace();
            }
        }
    }
}