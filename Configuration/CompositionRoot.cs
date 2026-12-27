using System;
using Microsoft.Extensions.DependencyInjection;
using Project.Configuration;
using AppStore.Core.Configuration;
using AppStore.Core.Data;
using AppStore.Core.Services;
using Project.Services;
using Project.Services.Packages;
using Project.ViewModels;

namespace Project.Configuration
{
    /// <summary>
    /// Composition root — registers all services and repositories.
    /// Single place for dependency injection configuration.
    /// </summary>
    public static class CompositionRoot
    {
        public static IServiceProvider Build(string? storageRoot = null)
        {
            var services = new ServiceCollection();
            storageRoot ??= Environment.GetEnvironmentVariable("APPSTORE_STORAGE_ROOT");
            if (string.IsNullOrWhiteSpace(storageRoot))
                storageRoot = System.IO.Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AppStore");

            // ── Configuration ──────────────────────────────────────────────────
            // Settings is a singleton, accessed via Settings.Instance
            services.AddSingleton(_ => Settings.Instance);

            // ── Password Hashing ───────────────────────────────────────────────
            // Default to BCrypt for new passwords, SHA-256 available for compat
            services.AddSingleton<IPasswordHasher, BCryptHasher>();
            services.AddSingleton<SHA256Hasher>();

            // ── Database / Repository ──────────────────────────────────────────
            var seedArchivePath = System.IO.Path.Combine(AppContext.BaseDirectory, "Resources",
                "DemoPackages", "Sublime Text.zip");
            services.AddScoped<PostgreSQLRepEF>(_ =>
                new PostgreSQLRepEF(seedArchivePath: seedArchivePath, seedStorageRoot: storageRoot));
            services.AddScoped<IRepository>(sp => sp.GetRequiredService<PostgreSQLRepEF>());

            // ── Services ───────────────────────────────────────────────────────
            services.AddSingleton<IThemeService, ThemeService>();
            services.AddSingleton<ILocalizationService, LocalizationService>();
            services.AddScoped<IAuthService, AuthService>();
            services.AddScoped<IStoreLibraryService>(sp =>
                new StoreLibraryService(sp.GetRequiredService<PostgreSQLRepEF>(), storageRoot));
            services.AddScoped<IPackagePublicationService>(sp =>
                new PackagePublicationService(sp.GetRequiredService<PostgreSQLRepEF>(), storageRoot));
            services.AddScoped<IPurchaseService>(sp =>
                new PurchaseService(sp.GetRequiredService<PostgreSQLRepEF>(), storageRoot));

            // Health check БД: пинг по строке подключения, без EF-контекста
            services.AddSingleton<IHealthCheckService>(sp =>
                new DatabaseHealthCheckService(Settings.Instance.ConnectionString));

            // ── ViewModels ─────────────────────────────────────────────────────
            services.AddTransient<MainViewModel>();
            services.AddTransient<AddEditAppViewModel>();
            services.AddTransient<ProfileViewModel>();

            // ── Views (Windows) ────────────────────────────────────────────────
            services.AddTransient<Views.LoginWindow>();
            services.AddTransient<Views.MainWindow>();
            services.AddTransient<Views.AddEditWindow>();
            services.AddTransient<Views.AppDetailView>();
            services.AddTransient<Views.ProfilePopup>();

            var provider = services.BuildServiceProvider();
            return provider;
        }
    }
}