using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Infrastructure;
using AppStore.Core.Configuration;
using Project.Services;
using Project.Services.Packages;

namespace AppStore.Core.Data
{
    public class PostgreDbContext : DbContext
    {
        public DbSet<App> Apps { get; set; } = null!;
        public DbSet<User> Users { get; set; } = null!;
        public DbSet<UsersApps> UserAppLinks { get; set; } = null!;
        public DbSet<Purchase> Purchases { get; set; } = null!;
        public DbSet<AppPackage> AppPackages { get; set; } = null!;
        public DbSet<AppRating> AppRatings { get; set; } = null!;
        public DbSet<UserProfile> UserProfiles { get; set; } = null!;

        // Справочники каталога
        public DbSet<Country> Countries { get; set; } = null!;
        public DbSet<Developer> Developers { get; set; } = null!;
        public DbSet<CatalogCategory> Categories { get; set; } = null!;
        public DbSet<AgeRating> AgeRatings { get; set; } = null!;
        public DbSet<Tag> Tags { get; set; } = null!;
        public DbSet<AppTag> AppTags { get; set; } = null!;

        public PostgreDbContext(DbContextOptions<PostgreDbContext> options)
            : base(options) { }

        internal PostgreDbContext(DbContextOptions options) : base(options) { }

        public PostgreDbContext() { }

        protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder)
        {
            if (!optionsBuilder.IsConfigured)
                optionsBuilder
                    .UseNpgsql(Settings.Instance.ConnectionString, npgsql =>
                    {
                        npgsql.EnableRetryOnFailure(
                            maxRetryCount: 3,
                            maxRetryDelay: TimeSpan.FromSeconds(5),
                            errorCodesToAdd: null);
                    });
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<App>(e =>
            {
                e.ToTable("apps", table =>
                {
                    table.HasCheckConstraint("ck_apps_price", "price >= 0 AND price <> 'NaN'::numeric");
                    table.HasCheckConstraint("ck_apps_discount_percent", "discount_percent BETWEEN 0 AND 99");
                });

                e.HasKey(a => a.Id);

                e.Property(a => a.Id).HasColumnName("id");
                e.Property(a => a.ShortName).HasColumnName("short_name");
                e.Property(a => a.FullName).HasColumnName("full_name");
                e.Property(a => a.Description).HasColumnName("description");
                e.Property(a => a.DescriptionEn).HasColumnName("description_en");
                e.Property(a => a.Rating).HasColumnName("rating");
                e.Property(a => a.RatingCount).HasColumnName("rating_count");
                e.Property(a => a.Price).HasColumnName("price").HasColumnType("numeric(12,2)");
                e.Property(a => a.Version).HasColumnName("version");
                e.Property(a => a.SizeMB).HasColumnName("size_mb");
                e.Property(a => a.Color).HasColumnName("color");
                e.Property(a => a.IsFeatured).HasColumnName("is_featured");
                e.Property(a => a.IsInStock).HasColumnName("is_in_stock");
                e.Property(a => a.DownloadCount).HasColumnName("download_count");
                e.Property(a => a.DiscountPercent).HasColumnName("discount_percent").HasColumnType("numeric");
                e.Property(a => a.ReleaseDate)
                    .HasColumnName("release_date")
                    .HasColumnType("timestamp without time zone");

                // Справочники: приложение ссылается на категорию, разработчика,
                // страну и возрастную маркировку по внешним ключам.
                e.Property(a => a.DeveloperId).HasColumnName("developer_id");
                e.Property(a => a.CategoryId).HasColumnName("category_id");
                e.Ignore(a => a.CountryId);                e.Ignore(a => a.Developer);
                e.Ignore(a => a.Category);
                e.Ignore(a => a.Country);
                e.Ignore(a => a.AgeRating);
                e.Ignore(a => a.Tags);
                e.Property(a => a.AgeRatingId).HasColumnName("age_rating_id");

                e.HasOne<Developer>()
                    .WithMany()
                    .HasForeignKey(a => a.DeveloperId)
                    .OnDelete(DeleteBehavior.Restrict);
                e.HasOne<CatalogCategory>()
                    .WithMany()
                    .HasForeignKey(a => a.CategoryId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasOne<AgeRating>()
                    .WithMany()
                    .HasForeignKey(a => a.AgeRatingId)
                    .OnDelete(DeleteBehavior.Restrict);

                e.HasIndex(a => a.CategoryId).HasDatabaseName("ix_apps_category");
                e.HasIndex(a => a.DeveloperId).HasDatabaseName("ix_apps_developer");

                e.Ignore(a => a.FinalPrice);
                e.Ignore(a => a.IsDownloaded);
            });

            modelBuilder.Entity<User>(e =>
            {
                e.ToTable("users", t =>
                    t.HasCheckConstraint("ck_users_balance", "balance >= 0 AND balance <> 'NaN'::numeric"));

                e.HasKey(u => u.Id);

                e.Property(u => u.Id).HasColumnName("id");
                e.Property(u => u.Login).HasColumnName("login");
                e.Property(u => u.PasswordHash).HasColumnName("password_hash");
                e.Property(u => u.Role).HasColumnName("role");
                e.Property(u => u.Balance).HasColumnName("balance").HasColumnType("numeric(12,2)");
                e.Property(u => u.ProfileId).HasColumnName("profile_id");

                // персональные данные и настройки живут в user_profiles
                e.Ignore(u => u.FirstName);
                e.Ignore(u => u.LastName);
                e.Ignore(u => u.Email);
                e.Ignore(u => u.AvatarColor);
                e.Ignore(u => u.Language);
                e.Ignore(u => u.Theme);
                e.Ignore(u => u.Profile);

                // Уникальность логина: без индекса AddUser может вставить
                // дубли, а GetUserByLogin (FirstOrDefault) тогда выдаёт
                // неоднозначный результат. ADO-вариант схемы объявляет
                // login text not null unique – EF-модель обязана совпадать.
                e.HasIndex(u => u.Login).IsUnique().HasDatabaseName("IX_users_login");

                e.Ignore(u => u.AvatarLetter);
            });

            modelBuilder.Entity<UsersApps>(e =>
            {
                e.ToTable("users_apps");

                e.HasKey(x => new { x.UserId, x.AppId });

                e.Property(x => x.UserId).HasColumnName("user_id");
                e.Property(x => x.AppId).HasColumnName("app_id");
                e.Property(x => x.InstalledAt)
                    .HasColumnName("installed_at")
                    .HasColumnType("timestamp without time zone");

                e.HasOne<User>()
                    .WithMany()
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne<App>()
                    .WithMany()
                    .HasForeignKey(x => x.AppId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<Purchase>(e =>
            {
                e.ToTable("purchases", t =>
                    t.HasCheckConstraint("ck_purchases_price_paid", "price_paid >= 0 AND price_paid <> 'NaN'::numeric"));

                e.HasKey(p => new { p.UserId, p.AppId });
                e.Property(p => p.UserId).HasColumnName("user_id");
                e.Property(p => p.AppId).HasColumnName("app_id");
                e.Property(p => p.PricePaid).HasColumnName("price_paid").HasColumnType("numeric(12,2)");
                e.Property(p => p.PurchasedAt).HasColumnName("purchased_at")
                    .HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
                e.HasIndex(p => p.AppId).HasDatabaseName("ix_purchases_app_id");

                e.HasOne<User>().WithMany().HasForeignKey(p => p.UserId).OnDelete(DeleteBehavior.Restrict);
                e.HasOne<App>().WithMany().HasForeignKey(p => p.AppId).OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AppPackage>(e =>
            {
                e.ToTable("app_packages", t =>
                    t.HasCheckConstraint("ck_app_packages_sizes", "zip_size_bytes > 0 AND unpacked_size_bytes > 0"));

                e.HasKey(p => p.AppId);
                e.Property(p => p.AppId).HasColumnName("app_id").ValueGeneratedNever();
                e.Property(p => p.ZipSizeBytes).HasColumnName("zip_size_bytes");
                e.Property(p => p.UnpackedSizeBytes).HasColumnName("unpacked_size_bytes");
                e.Property(p => p.PayloadSha256).HasColumnName("payload_sha256").HasMaxLength(64).IsRequired();
                e.Property(p => p.EntryExePath).HasColumnName("entry_exe_path").IsRequired();

                e.HasOne<App>().WithOne().HasForeignKey<AppPackage>(p => p.AppId).OnDelete(DeleteBehavior.Restrict);
            });

            modelBuilder.Entity<AppRating>(e =>
            {
                e.ToTable("app_ratings", t =>
                    t.HasCheckConstraint("ck_app_ratings_value", "value between 1 and 5"));

                e.HasKey(x => new { x.UserId, x.AppId });

                e.Property(x => x.UserId).HasColumnName("user_id");
                e.Property(x => x.AppId).HasColumnName("app_id");
                e.Property(x => x.Value).HasColumnName("value");
                e.Property(x => x.RatedAt)
                    .HasColumnName("rated_at")
                    .HasColumnType("timestamp without time zone");

                e.HasOne<User>()
                    .WithMany()
                    .HasForeignKey(x => x.UserId)
                    .OnDelete(DeleteBehavior.Cascade);

                e.HasOne<App>()
                    .WithMany()
                    .HasForeignKey(x => x.AppId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<UserProfile>(e =>
            {
                e.ToTable("user_profiles");
                e.HasKey(p => p.Id);
                e.Property(p => p.Id).HasColumnName("id");
                e.Property(p => p.UserId).HasColumnName("user_id");
                e.Property(p => p.FirstName).HasColumnName("first_name").HasMaxLength(80);
                e.Property(p => p.LastName).HasColumnName("last_name").HasMaxLength(80);
                e.Property(p => p.Email).HasColumnName("email").HasMaxLength(120);
                e.Property(p => p.AvatarColor).HasColumnName("avatar_color").HasMaxLength(9);
                e.Property(p => p.Language).HasColumnName("language").HasMaxLength(5);
                e.Property(p => p.Theme).HasColumnName("theme").HasMaxLength(10);
                e.HasIndex(p => p.UserId).IsUnique().HasDatabaseName("ux_user_profiles_user");
                e.HasOne<User>()
                    .WithMany()
                    .HasForeignKey(p => p.UserId)
                    .OnDelete(DeleteBehavior.Cascade);
            });

            // ── Справочники каталога ────────────────────────────────────────
            modelBuilder.Entity<Country>(e =>
            {
                e.ToTable("countries");
                e.HasKey(c => c.Id);
                e.Property(c => c.Id).HasColumnName("id");
                e.Property(c => c.IsoCode).HasColumnName("iso_code").HasMaxLength(2);
                e.Property(c => c.Name).HasColumnName("name").HasMaxLength(80);
                e.HasIndex(c => c.IsoCode).IsUnique().HasDatabaseName("ux_countries_iso");
                e.Ignore(c => c.Developers);
                e.Ignore(c => c.Apps);
            });

            modelBuilder.Entity<Developer>(e =>
            {
                e.ToTable("developers");
                e.HasKey(d => d.Id);
                e.Property(d => d.Id).HasColumnName("id");
                e.Property(d => d.Name).HasColumnName("name").HasMaxLength(120);
                e.Property(d => d.CountryId).HasColumnName("country_id");
                e.Property(d => d.Website).HasColumnName("website").HasMaxLength(200);
                e.Property(d => d.FoundedYear).HasColumnName("founded_year");
                e.HasIndex(d => d.Name).IsUnique().HasDatabaseName("ux_developers_name");
                e.HasOne<Country>()
                    .WithMany()
                    .HasForeignKey(d => d.CountryId)
                    .OnDelete(DeleteBehavior.SetNull);
                e.Ignore(d => d.Country);
                e.Ignore(d => d.Apps);
            });

            modelBuilder.Entity<CatalogCategory>(e =>
            {
                e.ToTable("categories");
                e.HasKey(c => c.Id);
                e.Property(c => c.Id).HasColumnName("id");
                e.Property(c => c.Name).HasColumnName("name").HasMaxLength(60);
                e.HasIndex(c => c.Name).IsUnique().HasDatabaseName("ux_categories_name");
                e.Ignore(c => c.Apps);
            });

            modelBuilder.Entity<AgeRating>(e =>
            {
                e.ToTable("age_ratings");
                e.HasKey(a => a.Id);
                e.Property(a => a.Id).HasColumnName("id");
                e.Property(a => a.Label).HasColumnName("label").HasMaxLength(10);
                e.HasIndex(a => a.Label).IsUnique().HasDatabaseName("ux_age_ratings_label");
                e.Ignore(a => a.Apps);
            });

            modelBuilder.Entity<Tag>(e =>
            {
                e.ToTable("tags");
                e.HasKey(t => t.Id);
                e.Property(t => t.Id).HasColumnName("id");
                e.Property(t => t.Name).HasColumnName("name").HasMaxLength(60);
                e.HasIndex(t => t.Name).IsUnique().HasDatabaseName("ux_tags_name");
                e.Ignore(t => t.Apps);
            });

            modelBuilder.Entity<AppTag>(e =>
            {
                e.ToTable("app_tags");
                e.HasKey(x => new { x.AppId, x.TagId });
                e.Property(x => x.AppId).HasColumnName("app_id");
                e.Property(x => x.TagId).HasColumnName("tag_id");
                e.HasOne<App>()
                    .WithMany()
                    .HasForeignKey(x => x.AppId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.HasOne<Tag>()
                    .WithMany()
                    .HasForeignKey(x => x.TagId)
                    .OnDelete(DeleteBehavior.Cascade);
                e.Ignore(x => x.App);
                e.Ignore(x => x.Tag);
            });
        }
    }

    public class PostgreSQLRepEF : BaseRepository, IStoreLibraryData
    {
        private readonly PostgreDbContext _db;
        private readonly DbContextOptions _purchaseOptions;
        private readonly StoreSessions _storeSessions;
        private Guid _userId => _storeSessions.Current.UserId;
        StoreSessions IStoreLibraryData.Sessions => _storeSessions;

        public PostgreSQLRepEF(Guid currentUserId = default, string? seedArchivePath = null, string? seedStorageRoot = null)
            : this(new PostgreDbContext(), currentUserId, seedArchivePath, seedStorageRoot) { }

        /// <summary>Использовать настроенный контекст. Его временем жизни управляет вызывающий код.</summary>
        public PostgreSQLRepEF(PostgreDbContext db, Guid currentUserId, string? seedArchivePath = null, string? seedStorageRoot = null)
        {
            _storeSessions = new StoreSessions(currentUserId);
            _db = db;
            _purchaseOptions = (DbContextOptions)db.GetService<IDbContextOptions>();

            // Схема управляется миграциями EF Core. Migrate() применяет миграции
            // и ведёт журнал __EFMigrationsHistory.
            // Для БД, созданной вне миграций (EnsureCreated()/ADO-репозиторий),
            // выполняется baseline: InitialCreate регистрируется как применённая,
            // а последующие миграции (например, уникальный индекс логина) честно
            // применяются. Ошибки миграций не глотаются – сбой виден вызывающему
            // коду и не оставляет БД «молча» без новых миграций.
            BaselineMigrationsIfNeeded();
            _db.Database.Migrate();

            // The bundled archive belongs only to a newly seeded catalog.
            var freshCatalog = !_db.Apps.Any();
            var freshUsers = !_db.Users.Any();
            if (freshCatalog)
                SeedAppsToDb();

            if (freshUsers)
                SeedUsersToDb();

            if (freshCatalog && freshUsers && seedArchivePath is not null &&
                seedStorageRoot is not null && File.Exists(seedArchivePath))
                Task.Run(() => SeedCatalogPackagesAsync(seedArchivePath, seedStorageRoot, currentUserId))
                    .GetAwaiter().GetResult();
        }

        private async Task SeedCatalogPackagesAsync(string archivePath, string storageRoot, Guid previousUserId)
        {
            // Bootstrap publication is limited to this newly created demo catalog.
            // Reuse publication validation and transactional file promotion.
            var adminId = _db.Users.Single(u => u.Role == UserRole.Admin).Id;
            SetCurrentUser(adminId);
            try
            {
                var publication = new PackagePublicationService(this, storageRoot);
                foreach (var app in GetAllApps())
                    await publication.PublishAsync(app, true, archivePath, "Sublime Text/sublime_text.exe")
                        .ConfigureAwait(false);
            }
            finally
            {
                SetCurrentUser(previousUserId);
                _db.ChangeTracker.Clear();
            }
        }

        public override void SetCurrentUser(Guid? userId)
        {
            _storeSessions.SetCurrentUser(userId);
        }

        async Task<decimal?> IStoreLibraryData.ReadBalanceAsync(Guid userId, CancellationToken ct)
        {
            await using var db = new PostgreDbContext(_purchaseOptions);
            return await db.Users.Where(u => u.Id == userId).Select(u => (decimal?)u.Balance)
                .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        }

        async Task<List<StoreRow>> IStoreLibraryData.ReadStoreAsync(Guid userId, Guid? appId, CancellationToken ct)
        {
            await using var db = new PostgreDbContext(_purchaseOptions);
            // One statement for the offer, entitlement, package and display names. Fetch tags in one more
            // rather than duplicating the full card once per tag or querying each app separately.
            var rows = await QueryStore(db, userId, appId).ToListAsync(ct).ConfigureAwait(false);
            if (rows.Count == 0)
                return rows;

            var ids = rows.Select(row => row.App.Id).ToArray();
            var tags = await (from link in db.AppTags
                              join tag in db.Tags on link.TagId equals tag.Id
                              where ids.Contains(link.AppId)
                              orderby tag.Name
                              select new { link.AppId, tag.Name }).ToListAsync(ct).ConfigureAwait(false);
            var byApp = tags.ToLookup(t => t.AppId, t => t.Name);
            foreach (var row in rows)
                row.App.Tags = byApp[row.App.Id].ToList();
            return rows;
        }

        internal static IQueryable<StoreRow> QueryStore(PostgreDbContext db, Guid userId, Guid? appId)
        {
            var purchases = db.Purchases.Where(p => userId != Guid.Empty && p.UserId == userId);
            var ratings = db.AppRatings.Where(r => userId != Guid.Empty && r.UserId == userId);
            var apps = appId is Guid id
                ? db.Apps.Where(a => a.Id == id)
                : db.Apps.AsQueryable();
            return (from app in apps
                    join viewer in db.Users on userId equals viewer.Id into viewers
                    from viewer in viewers.DefaultIfEmpty()
                    let canManageCatalog = userId != Guid.Empty && viewer != null && viewer.Role == UserRole.Admin
                    where appId != null || app.IsInStock || purchases.Any(p => p.AppId == app.Id) || canManageCatalog
                    join package in db.AppPackages on app.Id equals package.AppId into packages
                    from package in packages.DefaultIfEmpty()
                    join category in db.Categories on app.CategoryId equals (Guid?)category.Id into categories
                    from category in categories.DefaultIfEmpty()
                    join developer in db.Developers on app.DeveloperId equals (Guid?)developer.Id into developers
                    from developer in developers.DefaultIfEmpty()
                    join country in db.Countries on developer.CountryId equals (Guid?)country.Id into countries
                    from country in countries.DefaultIfEmpty()
                    join age in db.AgeRatings on app.AgeRatingId equals (Guid?)age.Id into ages
                    from age in ages.DefaultIfEmpty()
                    orderby app.FullName, app.Id
                    select new
                    {
                        App = app, Package = package, Category = category.Name, Developer = developer.Name,
                        Country = country.IsoCode, Age = age.Label,
                        Owned = purchases.Any(p => p.AppId == app.Id),
                        CanManageCatalog = canManageCatalog,
                        UserRating = ratings.Where(r => r.AppId == app.Id).Select(r => (int?)r.Value).FirstOrDefault()
                    }).AsNoTracking().Select(row => HydrateStoreRow(row.App, row.Package, row.Category,
                        row.Developer, row.Country, row.Age, row.Owned, row.UserRating, row.CanManageCatalog));
        }

        private static StoreRow HydrateStoreRow(App app, AppPackage? package, string? category, string? developer,
            string? country, string? age, bool owned, int? userRating, bool canManageCatalog)
        {
            app.Category = category ?? "";
            app.Developer = developer ?? "";
            app.Country = country ?? "";
            app.AgeRating = age ?? "";
            return new StoreRow(app, package, owned, userRating, canManageCatalog);
        }

        async Task<StoreOwnedApp?> IStoreLibraryData.ReadOwnedAsync(Guid userId, Guid appId, CancellationToken ct)
        {
            await using var db = new PostgreDbContext(_purchaseOptions);
            // Inner join with purchases: neither a legacy installation row nor a local path grants anything.
            return await (from purchase in db.Purchases
                          where purchase.UserId == userId && purchase.AppId == appId
                          join app in db.Apps on purchase.AppId equals app.Id
                          join package in db.AppPackages on app.Id equals package.AppId into packages
                          from package in packages.DefaultIfEmpty()
                          select new StoreOwnedApp(package)).AsNoTracking()
                .SingleOrDefaultAsync(ct).ConfigureAwait(false);
        }

        internal async Task<StoreSession> GetPublicationAdminAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = _storeSessions.Current;
            await using var db = new PostgreDbContext(_purchaseOptions);
            if (session.UserId == Guid.Empty || !await db.Users.AnyAsync(u => u.Id == session.UserId && u.Role == UserRole.Admin,
                cancellationToken).ConfigureAwait(false))
                throw new UnauthorizedAccessException("Only a signed-in administrator can publish a package.");
            _storeSessions.EnsureCurrent(session);
            return session;
        }

        internal AppPackage? GetPublishedPackage(Guid appId)
        {
            using var db = new PostgreDbContext(_purchaseOptions);
            return db.AppPackages.AsNoTracking().SingleOrDefault(p => p.AppId == appId);
        }

        internal async Task PublishPackageAsync(StoreSession session, App app, bool isEditMode, AppPackage package,
            double sizeMB, PublicationFile file, CancellationToken cancellationToken, AppPackage? expectedPackage = null)
        {
            var appId = package.AppId;
            string? insertedBy = null;
            string? previousVersion = null;
            await using var strategyContext = new PostgreDbContext(_purchaseOptions);
            try
            {
                await strategyContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
                {
                    // Track fresh entities for every attempt, keeping session changes out of this transaction.
                    await using var db = new PostgreDbContext(_purchaseOptions);
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
                        .ConfigureAwait(false);
                    await LockPublicationAsync(db, appId, ct).ConfigureAwait(false);
                    var existingPackage = await ReadPackageVersionAsync(db, appId, ct).ConfigureAwait(false);
                    if (file.IsPromoted && insertedBy is not null && existingPackage == insertedBy)
                    {
                        file.KeepPromotedOpen();
                        return; // A previous attempt committed but did not receive confirmation.
                    }

                    AppPackage? currentPackage = null;
                    if (expectedPackage is null)
                    {
                        if (existingPackage is not null)
                            throw new InvalidOperationException("This card already has a published package.");
                    }
                    else
                    {
                        if (!isEditMode || existingPackage is null ||
                            (previousVersion is not null && existingPackage != previousVersion))
                            throw new InvalidOperationException("The published package has changed. Reopen the editor.");
                        currentPackage = await db.AppPackages.SingleAsync(p => p.AppId == appId, ct).ConfigureAwait(false);
                        if (!SamePackage(currentPackage, expectedPackage))
                            throw new InvalidOperationException("The published package has changed. Reopen the editor.");
                        previousVersion = existingPackage;
                    }

                    var admins = await db.Users.FromSqlInterpolated(
                            $"SELECT * FROM users WHERE id = {session.UserId} AND role = {(int)UserRole.Admin} FOR SHARE")
                        .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                    _storeSessions.EnsureCurrent(session);
                    if (admins.Count == 0)
                        throw new UnauthorizedAccessException("Only a signed-in administrator can publish a package.");

                    var card = (await db.Apps.FromSqlInterpolated($"SELECT * FROM apps WHERE id = {appId} FOR NO KEY UPDATE")
                        .AsTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                    if ((card is not null) != isEditMode)
                        throw new InvalidOperationException(isEditMode ? "The catalog card does not exist." : "The catalog card already exists.");

                    await WriteCardAsync(db, card, app, appId, sizeMB, ct).ConfigureAwait(false);
                    if (currentPackage is null)
                        db.AppPackages.Add(package);
                    else
                    {
                        db.Entry(currentPackage).CurrentValues.SetValues(package);
                        // Even identical package metadata must receive a new xmin for commit reconciliation.
                        db.Entry(currentPackage).Property(p => p.PayloadSha256).IsModified = true;
                    }
                    await db.SaveChangesAsync(ct).ConfigureAwait(false);
                    insertedBy = await ReadPackageVersionAsync(db, appId, ct).ConfigureAwait(false)
                        ?? throw new InvalidOperationException("The package metadata was not saved.");

                    // Promotion and initiation of commit share the session gate; a stale
                    // editor cannot publish after logout, even if the same account signs back in.
                    await _storeSessions.Run(session, ct, () =>
                    {
                        file.Promote(expectedPackage is not null);
                        file.KeepPromotedOpen();
                        // Once the ZIP is visible, do not cancel the commit acknowledgement.
                        return tx.CommitAsync(CancellationToken.None);
                    }).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception publicationError) when (file.IsPromoted)
            {
                // A failed commit call is not proof of rollback. First wait for the original
                // transaction's lock to clear, then check the committed row on a new connection.
                bool confirmed;
                try
                {
                    confirmed = await strategyContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
                    {
                        await using var db = new PostgreDbContext(_purchaseOptions);
                        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
                            .ConfigureAwait(false);
                        await LockPublicationAsync(db, appId, ct).ConfigureAwait(false);
                        var version = await ReadPackageVersionAsync(db, appId, ct).ConfigureAwait(false);
                        if (insertedBy is not null && version == insertedBy)
                        {
                            file.KeepPromotedOpen();
                            return true;
                        }
                        if (version == previousVersion)
                        {
                            file.DeletePromoted(); // Restore old ZIP for replacement, or remove our new ZIP.
                            return false;
                        }
                        return false; // Unknown committed row: retain both candidates for recovery.
                    }, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception recoveryError)
                {
                    throw new AggregateException("Could not reconcile the publication; the ZIP may still be referenced.",
                        publicationError, recoveryError);
                }
                if (!confirmed)
                    throw;
            }
            file.ConfirmCommitted();
        }

        private static async Task WriteCardAsync(PostgreDbContext db, App? card, App app, Guid appId,
            double sizeMB, CancellationToken ct)
        {
            var values = new App { Id = appId };
            db.Entry(values).CurrentValues.SetValues(app);
            values.Id = appId;
            values.SizeMB = sizeMB;
            if (card is not null)
            {
                values.Rating = card.Rating;
                values.RatingCount = card.RatingCount;
                values.DownloadCount = card.DownloadCount;
            }
            ApplyDictionaries(db, values, app);

            var existingTags = await db.AppTags.Where(t => t.AppId == appId).ToListAsync(ct).ConfigureAwait(false);
            var tagIds = app.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()).Distinct()
                .Select(t => EnsureTag(db, t)).ToHashSet();
            if (card is null)
                db.Apps.Add(values);
            else
                db.Entry(card).CurrentValues.SetValues(values);

            db.AppTags.RemoveRange(existingTags.Where(t => !tagIds.Contains(t.TagId)));
            foreach (var tagId in tagIds.Except(existingTags.Select(t => t.TagId)))
                db.AppTags.Add(new AppTag { AppId = appId, TagId = tagId });
        }

        internal async Task UpdatePublishedCardAsync(App app, AppPackage expectedPackage, CancellationToken cancellationToken)
        {
            var session = _storeSessions.Current;
            if (session.UserId == Guid.Empty)
                throw new UnauthorizedAccessException("Only a signed-in administrator can edit a published card.");
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Ended);
            await using var strategyContext = new PostgreDbContext(_purchaseOptions);
            await strategyContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
            {
                await using var db = new PostgreDbContext(_purchaseOptions);
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct).ConfigureAwait(false);
                await LockPublicationAsync(db, app.Id, ct).ConfigureAwait(false);
                var admins = await db.Users.FromSqlInterpolated(
                        $"SELECT * FROM users WHERE id = {session.UserId} AND role = {(int)UserRole.Admin} FOR SHARE")
                    .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                _storeSessions.EnsureCurrent(session);
                if (admins.Count == 0)
                    throw new UnauthorizedAccessException("Only a signed-in administrator can edit a published card.");
                var package = await db.AppPackages.AsNoTracking().SingleOrDefaultAsync(p => p.AppId == app.Id, ct)
                    .ConfigureAwait(false);
                if (package is null || !SamePackage(package, expectedPackage))
                    throw new InvalidOperationException("The published package has changed. Reopen the editor.");
                var card = (await db.Apps.FromSqlInterpolated($"SELECT * FROM apps WHERE id = {app.Id} FOR NO KEY UPDATE")
                    .AsTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault()
                    ?? throw new InvalidOperationException("The catalog card does not exist.");
                await WriteCardAsync(db, card, app, app.Id, package.ZipSizeBytes / (1024d * 1024d), ct).ConfigureAwait(false);
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                await _storeSessions.Run(session, ct, () => tx.CommitAsync(CancellationToken.None)).ConfigureAwait(false);
            }, lifetime.Token).ConfigureAwait(false);
        }

        private static bool SamePackage(AppPackage current, AppPackage expected) =>
            current.AppId == expected.AppId &&
            current.ZipSizeBytes == expected.ZipSizeBytes &&
            current.UnpackedSizeBytes == expected.UnpackedSizeBytes &&
            string.Equals(current.PayloadSha256, expected.PayloadSha256, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(current.EntryExePath, expected.EntryExePath, StringComparison.Ordinal);

        // A per-card lock also works for a new card that has no row to lock yet.
        private static Task LockPublicationAsync(PostgreDbContext db, Guid appId, CancellationToken ct) =>
            db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtextextended({appId.ToString("D")}, 0))", ct);

        // xmin identifies the inserting transaction; equal payloads alone cannot identify our operation.
        private static Task<string?> ReadPackageVersionAsync(PostgreDbContext db, Guid appId, CancellationToken ct) =>
            db.Database.SqlQuery<string>($"SELECT xmin::text AS \"Value\" FROM app_packages WHERE app_id = {appId}")
                .SingleOrDefaultAsync(ct);

        internal async Task<PurchaseResult> PurchaseAsync(Guid appId, decimal confirmedPrice,
            Func<AppPackage, CancellationToken, (PurchaseStatus? Failure, IDisposable? Lease)> checkPackage,
            CancellationToken cancellationToken, Guid? expectedUserId = null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = _storeSessions.Current;
            var userId = session.UserId;
            if (userId == Guid.Empty || (expectedUserId.HasValue && expectedUserId.Value != userId))
                return new(PurchaseStatus.NotAuthenticated);
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, session.Ended);

            // Separate from the session's long-lived context and each retry's tracked writes.
            await using var strategyContext = new PostgreDbContext(_purchaseOptions);
            return await strategyContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
            {
                await using var db = new PostgreDbContext(_purchaseOptions);
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct)
                    .ConfigureAwait(false);

                // Wallet first: serialize all purchases for this account, even for different apps.
                var buyer = (await db.Users.FromSqlInterpolated($"SELECT * FROM users WHERE id = {userId} FOR NO KEY UPDATE")
                    .AsTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                if (buyer is null)
                    return new PurchaseResult(PurchaseStatus.AccountNotFound);

                // Check entitlement before sale/catalog/package checks, including after an ambiguous commit retry.
                var owned = await db.Purchases.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == userId && p.AppId == appId, ct)
                    .ConfigureAwait(false);
                if (owned is not null)
                    return new PurchaseResult(PurchaseStatus.AlreadyOwned, buyer.Balance, PricePaid: owned.PricePaid);

                // Hold shared row locks against changes to the offer and its publication until commit.
                var app = (await db.Apps.FromSqlInterpolated($"SELECT * FROM apps WHERE id = {appId} FOR SHARE")
                    .AsNoTracking().ToListAsync(ct).ConfigureAwait(false)).SingleOrDefault();
                if (app is null)
                    return new PurchaseResult(PurchaseStatus.AppNotFound, buyer.Balance);
                if (!app.IsInStock)
                    return new PurchaseResult(PurchaseStatus.NotForSale, buyer.Balance);

                var price = StorePricing.FinalPrice(app.Price, app.DiscountPercent);
                if (price != confirmedPrice)
                    return new PurchaseResult(PurchaseStatus.PriceChanged, buyer.Balance, price);
                if (buyer.Balance < price)
                    return new PurchaseResult(PurchaseStatus.InsufficientFunds, buyer.Balance, price);

                var packages = await db.AppPackages.FromSqlInterpolated($"SELECT * FROM app_packages WHERE app_id = {appId} FOR SHARE")
                    .AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
                if (packages.Count == 0)
                    return new PurchaseResult(PurchaseStatus.PackageNotPublished, buyer.Balance, price);
                var (failure, lease) = checkPackage(packages.Single(), ct);
                using var packageLease = lease;
                if (failure is { } packageStatus)
                    return new PurchaseResult(packageStatus, buyer.Balance, price);

                buyer.Balance -= price;
                db.Purchases.Add(new Purchase { UserId = buyer.Id, AppId = appId, PricePaid = price });
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
                // Honor cancellation before committing, not while waiting for commit acknowledgement.
                ct.ThrowIfCancellationRequested();
                await _storeSessions.Run(session, ct, () => tx.CommitAsync(CancellationToken.None)).ConfigureAwait(false);
                return new PurchaseResult(PurchaseStatus.Purchased, buyer.Balance, price, price);
            }, lifetime.Token).ConfigureAwait(false);
        }

        /// <summary>
        /// Baseline существующей БД: если схема создана вне миграций
        /// (EnsureCreated()/ADO-репозиторий), таблицы есть, а журнал
        /// __EFMigrationsHistory пуст – регистрируем InitialCreate как
        /// применённую, чтобы Migrate() применил только недостающие миграции.
        /// </summary>
        private void BaselineMigrationsIfNeeded()
        {
            _db.Database.OpenConnection();
            try
            {
                var conn = _db.Database.GetDbConnection();

                bool schemaExists;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText =
                        "SELECT EXISTS (SELECT 1 FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'apps')";
                    schemaExists = Convert.ToBoolean(cmd.ExecuteScalar());
                }

                if (!schemaExists)
                    return;

                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText =
                        "CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\" (" +
                        "\"MigrationId\" character varying(150) NOT NULL, " +
                        "\"ProductVersion\" character varying(32) NOT NULL, " +
                        "CONSTRAINT \"PK___EFMigrationsHistory\" PRIMARY KEY (\"MigrationId\"))";
                    cmd.ExecuteNonQuery();
                }

                long historyRows;
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText = "SELECT COUNT(*) FROM \"__EFMigrationsHistory\"";
                    historyRows = Convert.ToInt64(cmd.ExecuteScalar());
                }

                if (historyRows > 0)
                    return;

                // На baseline-БД (ADO/EnsureCreated-схема) индекса логина может не
                // быть, и таблица может содержать дубликаты логинов. CREATE UNIQUE
                // INDEX миграции упадёт с сырой ошибкой Npgsql – выдаём понятную
                // ошибку с примерами до применения миграции.
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText =
                        "SELECT login FROM \"users\" WHERE login IS NOT NULL " +
                        "GROUP BY login HAVING COUNT(*) > 1 LIMIT 5";
                    using var reader = cmd.ExecuteReader();
                    var duplicates = new System.Collections.Generic.List<string>();
                    while (reader.Read())
                        duplicates.Add(reader.GetString(0));

                    if (duplicates.Count > 0)
                        throw new InvalidOperationException(
                            "Не удаётся применить миграцию AddUniqueIndexOnUserLogin: " +
                            "в таблице users есть дубликаты логинов (" +
                            string.Join(", ", duplicates) + "). " +
                            "Исправьте дубликаты и перезапустите приложение.");
                }

                var initial = _db.Database.GetMigrations().First();
                using (var cmd = conn.CreateCommand())
                {
                    cmd.CommandText =
                        "INSERT INTO \"__EFMigrationsHistory\" (\"MigrationId\", \"ProductVersion\") VALUES (@id, @version)";
                    var id = cmd.CreateParameter();
                    id.ParameterName = "id";
                    id.Value = initial;
                    cmd.Parameters.Add(id);
                    var version = cmd.CreateParameter();
                    version.ParameterName = "version";
                    version.Value = "8.0.0";
                    cmd.Parameters.Add(version);
                    cmd.ExecuteNonQuery();
                }
            }
            finally
            {
                _db.Database.CloseConnection();
            }
        }

        public override List<App> GetAllApps()
        {
            var apps = _db.Apps.OrderBy(a => a.FullName).ThenBy(a => a.Id).ToList();
            HydrateNames(apps);

            var installedIds =
                _userId == Guid.Empty
                    ? new HashSet<Guid>()
                    : _db
                        .UserAppLinks.Where(x => x.UserId == _userId)
                        .Select(x => x.AppId)
                        .ToHashSet();

            foreach (var app in apps)
                app.IsDownloaded = installedIds.Contains(app.Id);

            return apps;
        }

        public override App? GetAppById(Guid id)
        {
            var app = _db.Apps.FirstOrDefault(a => a.Id == id);
            if (app == null)
                return null;

            HydrateNames(new List<App> { app });

            app.IsDownloaded =
                _userId != Guid.Empty
                && _db.UserAppLinks.Any(x => x.UserId == _userId && x.AppId == id);

            return app;
        }

        public override void AddApp(App app)
        {
            ApplyDictionaries(app);
            _db.Apps.Add(app);
            _db.SaveChanges();
            ReplaceTags(app);
        }

        public override void UpdateApp(App app)
        {
            var existing = _db.Apps.FirstOrDefault(a => a.Id == app.Id);
            if (existing == null)
                throw new InvalidOperationException($"App with id {app.Id} not found.");

            existing.ShortName = app.ShortName;
            existing.FullName = app.FullName;
            existing.Description = app.Description;
            existing.DescriptionEn = app.DescriptionEn;
            existing.Rating = app.Rating;
            existing.RatingCount = app.RatingCount;
            existing.Price = app.Price;
            existing.Version = app.Version;
            existing.SizeMB = app.SizeMB;
            existing.Color = app.Color;
            existing.IsFeatured = app.IsFeatured;
            existing.IsInStock = app.IsInStock;
            existing.DownloadCount = app.DownloadCount;
            existing.DiscountPercent = app.DiscountPercent;
            existing.ReleaseDate = app.ReleaseDate;

            // Справочные поля приходят из UI строками — приводим к внешним ключам
            existing.DeveloperId = app.DeveloperId;
            existing.CategoryId = app.CategoryId;

            existing.AgeRatingId = app.AgeRatingId;
            ApplyDictionaries(existing, app);
            _db.SaveChanges();

            // Теги перезаписываются целиком (ReplaceTags) — берём список из UI,
            // иначе трекнутая сущность вернёт прежние связи и правка тегов
            // молча потеряется (найдено при smoke-тесте 15.11.2026).
            existing.Tags = app.Tags;
            ReplaceTags(existing);
        }

        public override void DeleteApp(Guid id)
        {
            var item = _db.Apps.FirstOrDefault(a => a.Id == id);
            if (item == null)
                return;

            var links = _db.UserAppLinks.Where(x => x.AppId == id).ToList();
            if (links.Count > 0)
                _db.UserAppLinks.RemoveRange(links);

            _db.Apps.Remove(item);
            _db.SaveChanges();
        }

        public override void DownloadApp(Guid appId)
        {
            if (_userId == Guid.Empty)
                return;

            var app = _db.Apps.FirstOrDefault(a => a.Id == appId);
            if (app == null)
                return;

            var record = _db.UserAppLinks.Find(_userId, appId);

            if (record == null)
            {
                _db.UserAppLinks.Add(
                    new UsersApps
                    {
                        UserId = _userId,
                        AppId = appId,
                        InstalledAt = DateTime.Now,
                    }
                );

                app.DownloadCount++;
            }
            else
            {
                record.InstalledAt = DateTime.Now;
            }

            _db.SaveChanges();
        }

        public override void UninstallApp(Guid appId)
        {
            if (_userId == Guid.Empty)
                return;

            var app = _db.Apps.FirstOrDefault(a => a.Id == appId);
            if (app == null)
                return;

            var record = _db.UserAppLinks.Find(_userId, appId);
            if (record == null)
                return;

            _db.UserAppLinks.Remove(record);

            if (app.DownloadCount > 0)
                app.DownloadCount--;

            _db.SaveChanges();
        }

        public override void RestoreDefaults()
        {
            if (_userId == Guid.Empty || !_db.Users.Any(u => u.Id == _userId && u.Role == UserRole.Admin))
                throw new UnauthorizedAccessException();

            _db.Database.CreateExecutionStrategy().Execute(() =>
            {
                using var tx = _db.Database.BeginTransaction();
                // Каскад касается только удаляемых карточек. FK RESTRICT не даст
                // потерять право или пакет, даже если они появились параллельно.
                _db.Apps.Where(app => !_db.Purchases.Any(p => p.AppId == app.Id)
                                      && !_db.AppPackages.Any(p => p.AppId == app.Id))
                    .ExecuteDelete();
                _db.ChangeTracker.Clear();
                SeedAppsToDb();
                tx.Commit();
            });
        }

        public override List<User> GetAllUsers()
        {
            var users = _db.Users.AsNoTracking().OrderBy(u => u.Login).ThenBy(u => u.Id).ToList();
            HydrateProfiles(users);
            return users;
        }

        public override User? GetUserByLogin(string login)
        {
            // A tracked User may predate a purchase; project the balance directly from PostgreSQL.
            var row = _db.Users.Where(u => u.Login.ToLower() == login.ToLower())
                .Select(u => new { User = u, u.Balance }).FirstOrDefault();
            if (row is null)
                return null;

            RefreshTrackedBalance(row.User, row.Balance);
            HydrateProfiles(new List<User> { row.User });
            return row.User;
        }

        public override void AddUser(User user)
        {
            AddUserWithProfile(user);
            _db.SaveChanges();
        }

        private void AddUserWithProfile(User user)
        {
            var profile = user.Profile ??= new UserProfile();
            profile.UserId = user.Id;
            _db.UserProfiles.Add(profile);
            user.ProfileId = profile.Id;

            _db.Users.Add(user);
        }

        public override void UpdateUser(User user)
        {
            var existing = _db.Users.FirstOrDefault(u => u.Id == user.Id);
            if (existing == null)
                throw new InvalidOperationException($"User with id {user.Id} not found.");
            existing.Login = user.Login;
            existing.PasswordHash = user.PasswordHash;
            existing.Role = user.Role;
            // Пользователь сессии может уже отслеживаться EF: не сохраняем баланс с профилем.
            var balance = _db.Entry(existing).Property(u => u.Balance);
            balance.CurrentValue = balance.OriginalValue;
            balance.IsModified = false;

            var profile = _db.UserProfiles.FirstOrDefault(p => p.UserId == user.Id);
            if (profile == null)
            {
                profile = new UserProfile { UserId = user.Id };
                _db.UserProfiles.Add(profile);
            }

            profile.FirstName = user.FirstName;
            profile.LastName = user.LastName;
            profile.Email = user.Email;
            profile.AvatarColor = user.AvatarColor;
            profile.Language = user.Language;
            profile.Theme = user.Theme;

            existing.ProfileId = profile.Id;
            _db.SaveChanges();
            var savedBalance = _db.Users.Where(u => u.Id == user.Id).Select(u => u.Balance).Single();
            RefreshTrackedBalance(existing, savedBalance);
            user.Balance = savedBalance;
            existing.Profile = profile;
            user.Profile = profile;
        }

        private void RefreshTrackedBalance(User user, decimal savedBalance)
        {
            var balance = _db.Entry(user).Property(u => u.Balance);
            balance.CurrentValue = savedBalance;
            balance.OriginalValue = savedBalance;
            balance.IsModified = false;
        }

        /// <summary>Оценка текущего пользователя для приложения (null — не оценивал).</summary>
        public override int? GetUserRating(Guid appId)
        {
            if (_userId == Guid.Empty)
                return null;

            return _db.AppRatings
                .AsNoTracking()
                .Where(r => r.UserId == _userId && r.AppId == appId)
                .Select(r => (int?)r.Value)
                .FirstOrDefault();
        }

        /// <summary>
        /// Поставить или изменить оценку 1–5 (APP-003).
        /// Оценка сохраняется в app_ratings, агрегат apps.rating/rating_count
        /// пересчитывается по накопленной сумме.
        /// </summary>
        public override void RateApp(Guid appId, int value)
        {
            var aggregate = SaveRating(_userId, appId, value, requirePurchase: false);
            // Legacy CRUD callers may already hold this tracked card. Do not write stale
            // aggregate values on a later SaveChanges in the session's long-lived context.
            if (_db.Apps.Local.FirstOrDefault(a => a.Id == appId) is { } tracked)
            {
                var rating = _db.Entry(tracked).Property(a => a.Rating);
                rating.CurrentValue = rating.OriginalValue = aggregate.rating;
                rating.IsModified = false;
                var count = _db.Entry(tracked).Property(a => a.RatingCount);
                count.CurrentValue = count.OriginalValue = aggregate.count;
                count.IsModified = false;
            }
        }

        void IStoreLibraryData.SaveRating(StoreSession session, Guid appId, int value)
        {
            _storeSessions.EnsureCurrent(session);
            SaveRating(session.UserId, appId, value, requirePurchase: true);
        }

        private (double rating, int count) SaveRating(Guid userId, Guid appId, int value, bool requirePurchase)
        {
            if (userId == Guid.Empty)
                throw new InvalidOperationException("No user is logged in.");

            if (value < RatingAggregator.MinValue || value > RatingAggregator.MaxValue)
                throw new ArgumentOutOfRangeException(nameof(value), "Оценка должна быть от 1 до 5.");

            using var strategyContext = new PostgreDbContext(_purchaseOptions);
            return strategyContext.Database.CreateExecutionStrategy().Execute(() =>
            {
                using var db = new PostgreDbContext(_purchaseOptions);
                using var tx = db.Database.BeginTransaction(IsolationLevel.ReadCommitted);
                // Serialize votes for this card across independent sessions; aggregate reads occur
                // only after the previous writer commits. Different cards remain independent.
                var app = db.Apps.FromSqlInterpolated($"SELECT * FROM apps WHERE id = {appId} FOR NO KEY UPDATE")
                    .AsTracking().ToList().SingleOrDefault()
                    ?? throw new InvalidOperationException($"App with id {appId} not found.");
                if (requirePurchase && !db.Purchases.Any(p => p.UserId == userId && p.AppId == appId))
                    throw new UnauthorizedAccessException("The current account does not own this app.");

                var existing = db.AppRatings.SingleOrDefault(r => r.UserId == userId && r.AppId == appId);
                if (existing == null)
                    db.AppRatings.Add(new AppRating { UserId = userId, AppId = appId, Value = value, RatedAt = DateTime.Now });
                else
                {
                    existing.Value = value;
                    existing.RatedAt = DateTime.Now;
                }

                var values = db.AppRatings.Where(r => r.AppId == appId && r.UserId != userId)
                    .Select(r => r.Value).ToList();
                values.Add(value);
                var aggregate = RatingAggregator.Calculate(values);
                (app.Rating, app.RatingCount) = aggregate;
                db.SaveChanges();
                tx.Commit();
                return aggregate;
            });
        }

        /// <summary>Подтянуть профили (персональные данные и настройки) к пользователям.</summary>
        private void HydrateProfiles(List<User> users)
        {
            if (users.Count == 0)
                return;

            var ids = users.Select(u => u.Id).ToList();
            var profiles = _db.UserProfiles.AsNoTracking().Where(p => ids.Contains(p.UserId)).ToDictionary(p => p.UserId);

            foreach (var user in users)
            {
                if (profiles.TryGetValue(user.Id, out var profile))
                {
                    user.Profile = profile;
                    user.ProfileId = profile.Id;
                }
                else
                {
                    user.Profile = new UserProfile { UserId = user.Id };
                }
            }
        }

        // ── Работа со справочниками ─────────────────────────────────────────
        //
        // Модель App хранит наименования справочных значений (Developer, Category,
        // Country, AgeRating, Tags) как немаркированные свойства: они удобны для
        // привязок UI. В базе эти значения нормализованы и связаны внешними
        // ключами, поэтому при чтении наименования восстанавливаются из
        // справочников, а при записи приводятся к идентификаторам строк.

        private static readonly Dictionary<string, string> CountryNames = new()
        {
            ["US"] = "США",
            ["RU"] = "Россия",
            ["BY"] = "Беларусь",
            ["DE"] = "Германия",
            ["GB"] = "Великобритания",
            ["SE"] = "Швеция",
            ["JP"] = "Япония",
            ["CA"] = "Канада",
            ["NL"] = "Нидерланды",
            ["AU"] = "Австралия",
            ["FR"] = "Франция",
            ["CN"] = "Китай",
            ["KR"] = "Республика Корея",
            ["UA"] = "Украина",
            ["IL"] = "Израиль",
        };

        /// <summary>Заполнить наименования справочных полей по внешним ключам.</summary>
        private void HydrateNames(List<App> apps)
        {
            if (apps.Count == 0)
                return;

            var categories = _db.Categories.ToDictionary(c => c.Id, c => c.Name);
            var developers = _db.Developers.ToDictionary(d => d.Id, d => d.Name);
            var countries = _db.Countries.ToDictionary(c => c.Id, c => c.IsoCode);
            var ageRatings = _db.AgeRatings.ToDictionary(a => a.Id, a => a.Label);

            var appIds = apps.Select(a => a.Id).ToList();
            var developerCountry = _db
                .Developers.Where(d => d.CountryId != null)
                .ToDictionary(d => d.Id, d => countries.TryGetValue(d.CountryId!.Value, out var iso) ? iso : string.Empty);

            var tagsByApp = _db
                .AppTags.Where(x => appIds.Contains(x.AppId))
                .Join(_db.Tags, x => x.TagId, t => t.Id, (x, t) => new { x.AppId, t.Name })
                .ToList()
                .GroupBy(x => x.AppId)
                .ToDictionary(g => g.Key, g => g.Select(v => v.Name).ToList());

            foreach (var app in apps)
            {
                app.Category =
                    app.CategoryId is Guid cid && categories.TryGetValue(cid, out var categoryName)
                        ? categoryName
                        : string.Empty;
                app.Developer =
                    app.DeveloperId is Guid did && developers.TryGetValue(did, out var developerName)
                        ? developerName
                        : string.Empty;
                app.Country =
                    app.DeveloperId is Guid devId && developerCountry.TryGetValue(devId, out var iso)
                        ? iso
                        : string.Empty;
                app.AgeRating =
                    app.AgeRatingId is Guid aid && ageRatings.TryGetValue(aid, out var label)
                        ? label
                        : string.Empty;
                app.Tags = tagsByApp.TryGetValue(app.Id, out var tags) ? tags : new List<string>();
            }
        }

        /// <summary>
        /// Привести справочные наименования приложения к внешним ключам,
        /// создавая недостающие строки справочников.
        /// </summary>
        private void ApplyDictionaries(App target, App? source = null) => ApplyDictionaries(_db, target, source);

        private static void ApplyDictionaries(PostgreDbContext db, App target, App? source)
        {
            if (source != null)
            {
                target.Developer = source.Developer;
                target.Category = source.Category;
                target.Country = source.Country;
                target.AgeRating = source.AgeRating;
            }

            if (!string.IsNullOrWhiteSpace(target.Category))
                target.CategoryId = EnsureCategory(db, target.Category);
            if (!string.IsNullOrWhiteSpace(target.Developer))
                target.DeveloperId = EnsureDeveloper(db, target.Developer, target.Country);

            if (!string.IsNullOrWhiteSpace(target.AgeRating))
                target.AgeRatingId = EnsureAgeRating(db, target.AgeRating);
        }

        /// <summary>Переписать связи «приложение — тег» по списку наименований.</summary>
        private void ReplaceTags(App app)
        {
            var links = _db.AppTags.Where(x => x.AppId == app.Id).ToList();
            if (links.Count > 0)
            {
                _db.AppTags.RemoveRange(links);
                _db.SaveChanges();
            }

            foreach (var name in app.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Distinct())
            {
                _db.AppTags.Add(new AppTag { AppId = app.Id, TagId = EnsureTag(_db, name) });
            }

            _db.SaveChanges();
        }

        private static Guid EnsureCountry(PostgreDbContext db, string isoCode)
        {
            var iso = isoCode.Trim().ToUpperInvariant();
            var existing = db.Countries.FirstOrDefault(c => c.IsoCode == iso);
            if (existing != null)
                return existing.Id;

            var country = new Country
            {
                IsoCode = iso,
                Name = CountryNames.TryGetValue(iso, out var name) ? name : iso,
            };
            db.Countries.Add(country);
            db.SaveChanges();
            return country.Id;
        }

        private static Guid EnsureDeveloper(PostgreDbContext db, string name, string? countryIso)
        {
            var trimmed = name.Trim();
            var countryId = string.IsNullOrWhiteSpace(countryIso)
                ? (Guid?)null
                : EnsureCountry(db, countryIso);

            var existing = db.Developers.FirstOrDefault(d => d.Name == trimmed);
            if (existing != null)
            {
                // страна разработчика хранится здесь, а не в приложении
                if (existing.CountryId == null && countryId != null)
                {
                    existing.CountryId = countryId;
                    db.SaveChanges();
                }

                return existing.Id;
            }

            var developer = new Developer { Name = trimmed, CountryId = countryId };
            db.Developers.Add(developer);
            db.SaveChanges();
            return developer.Id;
        }

        private static Guid EnsureCategory(PostgreDbContext db, string name)
        {
            var trimmed = name.Trim();
            var existing = db.Categories.FirstOrDefault(c => c.Name == trimmed);
            if (existing != null)
                return existing.Id;

            var category = new CatalogCategory { Name = trimmed };
            db.Categories.Add(category);
            db.SaveChanges();
            return category.Id;
        }

        private static Guid EnsureAgeRating(PostgreDbContext db, string label)
        {
            var trimmed = label.Trim();
            var existing = db.AgeRatings.FirstOrDefault(a => a.Label == trimmed);
            if (existing != null)
                return existing.Id;

            var rating = new AgeRating { Label = trimmed };
            db.AgeRatings.Add(rating);
            db.SaveChanges();
            return rating.Id;
        }

        private static Guid EnsureTag(PostgreDbContext db, string name)
        {
            var trimmed = name.Trim();
            var existing = db.Tags.FirstOrDefault(t => t.Name == trimmed);
            if (existing != null)
                return existing.Id;

            var tag = new Tag { Name = trimmed };
            db.Tags.Add(tag);
            db.SaveChanges();
            return tag.Id;
        }

        private void SeedAppsToDb()
        {
            var existingIds = _db.Apps.Select(a => a.Id).ToHashSet();
            var apps = SeedApps().Where(app => !existingIds.Contains(app.Id)).ToList();
            foreach (var app in apps)
            {
                ApplyDictionaries(app);
                _db.Apps.Add(app);
            }

            _db.SaveChanges();

            foreach (var app in apps)
                ReplaceTags(app);
        }

        private void SeedUsersToDb()
        {
            foreach (var user in SeedUsers())
                AddUserWithProfile(user);

            _db.SaveChanges();
        }
    }
}
