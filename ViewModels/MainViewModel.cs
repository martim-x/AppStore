using Project.Commands;
using Project.Converters;
using AppStore.Core.Data;
using Project.Services;
using Project.Services.Packages;
using Project.Views;
using System.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Project.ViewModels
{
    /// <summary>
    /// Root ViewModel. Owns all state visible to the main window:
    /// the current app list, filter settings, navigation state, and commands.
    /// Store ownership and installation are read from the authenticated snapshot.
    /// </summary>
    public sealed class MainViewModel : ViewModelBase
    {
        private readonly IRepository _repo;
        private readonly ILocalizationService _localization;
        private readonly IAuthService _auth;
        private readonly IThemeService _theme;
        private readonly IStoreLibraryService _store;
        private readonly IPurchaseService _purchase;
        private App[] _catalog = Array.Empty<App>();
        private App[] _library = Array.Empty<App>();
        private int _revision;
        private Guid? _renderedUserId;
        private readonly StoreOperationTracker _operations = new();
        private readonly DispatcherTimer _installationTimer;
        private bool _installationStorageUnavailable;
        public bool InstallationStorageUnavailable
        {
            get => _installationStorageUnavailable;
            private set => SetField(ref _installationStorageUnavailable, value);
        }
        private bool _loadFailed;
        public bool LoadFailed => _loadFailed;

        // ── backing fields ──────────────────────────────────────────────────
        private ObservableCollection<App> _apps = new();
        private ObservableCollection<App> _featuredApps = new();
        private App? _selectedApp;
        private string _searchQuery = string.Empty;
        private string _selectedCategory = "Discover";
        private decimal _maxPrice = 1000;
        private double _minRating;
        private string _sortBy = "featured";
        private bool _downloadedOnly;
        private bool _isDetailOpen;
        private string _currentLanguage = "en";
        private const int InitialVisibleCount = 6;
        private bool _showAllApps;
        private bool _hasMoreApps;
        private int? _userRating;

        // ── observable collections ──────────────────────────────────────────
        public ObservableCollection<App> Apps
        {
            get => _apps;
            set => SetField(ref _apps, value);
        }
        public ObservableCollection<App> FeaturedApps
        {
            get => _featuredApps;
            set => SetField(ref _featuredApps, value);
        }
        // ── selected app ────────────────────────────────────────────────────
        public App? SelectedApp
        {
            get => _selectedApp;
            set
            {
                SetField(ref _selectedApp, value);
                if (value != null)
                    IsDetailOpen = true;

                LoadUserRating();
                CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Оценка текущего пользователя для выбранного приложения (APP-003).
        /// null — пользователь ещё не оценивал приложение.
        /// </summary>
        public int? UserRating
        {
            get => _userRating;
            set
            {
                if (!SetField(ref _userRating, value))
                    return;

                OnPropertyChanged(nameof(UserRatingText));
            }
        }

        /// <summary>Текст «Ваша оценка: N» для панели деталей.</summary>
        public string UserRatingText => (_userRating ?? 0).ToString();

        // ── filter / search state ───────────────────────────────────────────
        public string SearchQuery
        {
            get => _searchQuery;
            set
            {
                if (!SetField(ref _searchQuery, value))
                    return;

                _showAllApps = false;
                RefreshList();
            }
        }

        public string SelectedCategory
        {
            get => _selectedCategory;
            set
            {
                if (!SetField(ref _selectedCategory, value))
                    return;
                _showAllApps = false;
                _downloadedOnly = false;
                OnPropertyChanged(nameof(DownloadedOnly));
                RefreshList();
                OnPropertyChanged(nameof(SelectedCategoryLabel));
            }
        }

        public decimal MaxPrice
        {
            get => _maxPrice;
            set
            {
                if (SetField(ref _maxPrice, value))
                    RefreshList();
            }
        }
        public double MinRating
        {
            get => _minRating;
            set
            {
                if (SetField(ref _minRating, value))
                    RefreshList();
            }
        }
        public string SortBy
        {
            get => _sortBy;
            set
            {
                if (SetField(ref _sortBy, value))
                    RefreshList();
            }
        }
        public bool DownloadedOnly
        {
            get => _downloadedOnly;
            set
            {
                if (SetField(ref _downloadedOnly, value))
                    RefreshList();
            }
        }

        // ── navigation state ────────────────────────────────────────────────
        public bool IsDetailOpen
        {
            get => _isDetailOpen;
            set => SetField(ref _isDetailOpen, value);
        }
        public string CurrentLanguage
        {
            get => _currentLanguage;
            set => SetField(ref _currentLanguage, value);
        }

        // ── computed ────────────────────────────────────────────────────────
        public string SelectedCategoryLabel => LocalizeCategory(_selectedCategory) ?? _selectedCategory;

        /// <summary>Локализовать категорию/раздел, если есть ключ локализации.</summary>
        private static string? LocalizeCategory(string? category)
        {
            if (string.IsNullOrEmpty(category))
                return category;

            // Навигационные разделы: CatDiscover, CatCategories, CatInstalled.
            var navKey = "Cat" + category;
            if (Application.Current.TryFindResource(navKey) is string navLabel)
                return navLabel;

            // Категории каталога (данные): Cat01Development…Cat10Health.
            var dataKey = category switch
            {
                "Development" => "Cat01Development",
                "Design" => "Cat02Design",
                "Productivity" => "Cat03Productivity",
                "Games" => "Cat04Games",
                "Media" => "Cat05Media",
                "Social" => "Cat06Social",
                "Utilities" => "Cat07Utilities",
                "Education" => "Cat08Education",
                "Finance" => "Cat09Finance",
                "Health" => "Cat10Health",
                _ => null,
            };
            if (dataKey != null && Application.Current.TryFindResource(dataKey) is string dataLabel)
                return dataLabel;

            return null;
        }

        public bool IsFeaturedVisible =>
            _selectedCategory == "Discover"
            && string.IsNullOrEmpty(_searchQuery)
            && FeaturedApps.Count > 0;
        public bool IsEmpty => Apps.Count == 0;
        public bool HasMoreApps
        {
            get => _hasMoreApps;
            private set => SetField(ref _hasMoreApps, value);
        }
        public int TotalCount => _catalog.Length;
        public int DownloadedCount => _library.Count(a => a.IsDownloaded);

        // ── auth ─────────────────────────────────────────────────────────────
        public IAuthService AuthService => _auth;
        public IThemeService ThemeService => _theme;
        public User? CurrentUser => _auth.CurrentUser;
        public bool IsAdmin => _auth.IsAdmin;

        // ── commands ─────────────────────────────────────────────────────────
        public ICommand DownloadCommand { get; }
        public ICommand OpenOwnedCommand { get; }
        public ICommand InstallOwnedCommand { get; }
        public ICommand CancelInstallCommand { get; }
        public ICommand RemoveOwnedCommand { get; }
        public ICommand OpenDetailCommand { get; }
        public ICommand CloseDetailCommand { get; }
        public ICommand SelectCategoryCommand { get; }
        public ICommand SwitchLanguageCommand { get; }
        public ICommand RateAppCommand { get; }
        public ICommand ClearSearchCommand { get; }
        public ICommand RefreshCommand { get; }
        public ICommand ShowMoreCommand { get; }
        public ICommand RestoreDefaultsCommand { get; }
        public ICommand LogoutCommand { get; }


        public event EventHandler? LogoutRequested;

        // ── constructor ──────────────────────────────────────────────────────
        public MainViewModel(
            IRepository repo,
            ILocalizationService localization,
            IAuthService auth,
            IThemeService theme, IStoreLibraryService store, IPurchaseService purchase
        )
        {
            _repo = repo;
            _localization = localization;
            _auth = auth;
            _theme = theme;
            _store = store;
            _purchase = purchase;
            _installationTimer = new DispatcherTimer(DispatcherPriority.Render)
            {
                Interval = TimeSpan.FromMilliseconds(33)
            };
            _installationTimer.Tick += (_, _) =>
            {
                foreach (var (appId, operation) in _operations.Installations)
                    UpdateInstallationDisplay(appId, true, operation.Percent);
            };

            // Apply this account's saved settings rather than the previous window's settings.
            if (_auth.CurrentUser is { } currentUser)
            {
                CurrentLanguage = currentUser.Language == "ru" ? "ru" : "en";
                _localization.SetLanguage(CurrentLanguage);
                _theme.SetTheme(currentUser.Theme == "dark");
            }

            OpenOwnedCommand = new RelayCommand<App>(async app => await RunOwnedActionAsync(app, "open"),
                app => CanActOn(app) && app!.CanOpenOwned);
            InstallOwnedCommand = new RelayCommand<App>(async app => await RunOwnedActionAsync(app, "install"),
                app => CanActOn(app) && app!.CanInstallOwned);
            CancelInstallCommand = new RelayCommand<App>(app =>
            {
                if (app is not null && _renderedUserId == _auth.CurrentUser?.Id)
                    _operations.Installation(app.Id)?.Cancel();
                CommandManager.InvalidateRequerySuggested();
            }, app => app is not null && _renderedUserId is Guid owner && _auth.CurrentUser?.Id == owner
                && _operations.Installation(app.Id)?.CanCancel == true);
            RemoveOwnedCommand = new RelayCommand<App>(async app => await RunOwnedActionAsync(app, "remove"),
                app => CanActOn(app) && app!.CanRemoveOwned);

            DownloadCommand = new RelayCommand<App>(async app => await PurchaseAsync(app), CanPurchaseApp);

            OpenDetailCommand = new RelayCommand<App>(app =>
            {
                if (app is null) return;
                SelectedApp = app;
                Reload();
            });
            CloseDetailCommand = new RelayCommand(() =>
            {
                IsDetailOpen = false;
                SelectedApp = null;
                _showAllApps = false;
                RefreshList();
            });

            SelectCategoryCommand = new RelayCommand<string>(cat =>
            {
                if (cat == null)
                    return;
                if (IsDetailOpen)
                {
                    IsDetailOpen = false;
                    SelectedApp = null;
                }
                if (cat == "Categories")
                {
                    _selectedCategory = "Categories";
                    RefreshList();
                    OnPropertyChanged(nameof(SelectedCategory));
                    OnPropertyChanged(nameof(SelectedCategoryLabel));
                }
                else
                {
                    if (SelectedCategory == cat)
                    {
                        _showAllApps = false;
                        RefreshList();
                    }
                    else
                    {
                        SelectedCategory = cat;
                    }
                    if (cat == "Installed") Reload();
                }
            });

            SwitchLanguageCommand = new RelayCommand<string>(lang =>
            {
                if (lang != null)
                    SwitchLanguage(lang);
            });

            RateAppCommand = new RelayCommand<string>(async value =>
            {
                if (int.TryParse(value, out var rating))
                    await RateSelectedAsync(rating);
            }, _ => SelectedApp is { CanOpenOwned: true } app && CanActOn(app));
            ClearSearchCommand = new RelayCommand(() => SearchQuery = string.Empty);
            RefreshCommand = new RelayCommand(Reload);
            ShowMoreCommand = new RelayCommand(() =>
            {
                if (!HasMoreApps) return;
                _showAllApps = true;
                RefreshList();
            });
            RestoreDefaultsCommand = new RelayCommand(() =>
            {
                if (!IsAdmin)
                    return;

                _repo.RestoreDefaults();
                Reload();
            }, () => IsAdmin);
            LogoutCommand = new RelayCommand(() =>
            {
                _operations.CancelInstallations();
                LogoutRequested?.Invoke(this, EventArgs.Empty);
            });

            Reload();
        }

        // ── public reload (called after add/edit/delete) ─────────────────────
        private bool CanPurchaseApp(App? app) => app is { IsOwned: false, CanPurchase: true } && !_operations.IsBusy(app.Id)
            && _renderedUserId is Guid owner && _auth.CurrentUser?.Id == owner
            && _catalog.Any(a => ReferenceEquals(a, app));

        private async Task PurchaseAsync(App? app)
        {
            if (!CanPurchaseApp(app) || app is null || _auth.CurrentUser is not User buyer) return;
            if (_operations.TryBegin(app.Id) is not { } operation) return;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                var card = await _store.GetCardAsync(app.Id);
                if (!ReferenceEquals(_auth.CurrentUser, buyer)) return;
                if (card is null || card.UserId != buyer.Id || !card.Entry.CanBuy)
                { ShowOwnedMessage("PurchaseUnavailable", "PurchaseResultTitle"); return; }
                var price = card.Entry.App.FinalPrice;
                bool isFree = price == 0;
                var dialog = new ConfirmDialog(Text("PurchaseTitle"), string.Empty,
                    Text("PurchaseBuy")) { Owner = Application.Current.MainWindow };
                dialog.SetEmphasizedMessage(Text(isFree ? "PurchaseFreeConfirmMessage" : "PurchaseConfirmMessage"),
                    card.Entry.App.FullName, isFree ? Text("PurchaseFreePrice") :
                        PriceConverter.FormatPaidPrice(price, CurrentLanguage));
                if (dialog.ShowDialog() != true || !ReferenceEquals(_auth.CurrentUser, buyer)) return;
                var result = await _purchase.PurchaseAsync(app.Id, price, buyer.Id);
                if (!ReferenceEquals(_auth.CurrentUser, buyer)) return;
                if (result.Status is PurchaseStatus.Purchased or PurchaseStatus.AlreadyOwned) return;
                ShowOwnedMessage(result.Status switch
                {
                    PurchaseStatus.PriceChanged => "PurchasePriceChanged",
                    PurchaseStatus.InsufficientFunds => "PurchaseInsufficient",
                    PurchaseStatus.PackageMissing or PurchaseStatus.PackageInvalid or PurchaseStatus.PackageInaccessible or PurchaseStatus.PackageNotPublished or PurchaseStatus.NotForSale => "PurchaseUnavailable",
                    _ => "OwnedActionChanged"
                }, "PurchaseResultTitle");
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Purchase failed: {0}", ex.GetType().Name);
                if (ReferenceEquals(_auth.CurrentUser, buyer)) ShowOwnedMessage("PurchaseUncertain", "PurchaseResultTitle");
            }
            finally
            {
                try { await ReloadAsync(); }
                finally { _operations.End(app.Id, operation); CommandManager.InvalidateRequerySuggested(); }
            }
        }

        private async Task RateSelectedAsync(int rating)
        {
            if (SelectedApp is not { CanOpenOwned: true } app || !CanActOn(app)
                || _auth.CurrentUser is not User user) return;

            // Only this application's operation is busy; rating does not lock the catalog.
            if (_operations.TryBegin(app.Id) is not { } operation) return;
            CommandManager.InvalidateRequerySuggested();
            try
            {
                var saved = await _store.RateInstalledAppAsync(app.Id, rating, user.Id);
                if (!ReferenceEquals(_auth.CurrentUser, user)) return;
                if (!saved)
                {
                    if (SelectedApp?.Id == app.Id) ShowOwnedMessage("RatingRequiresInstallation", "RatingActionTitle");
                    await ReloadAsync(); // local installation may have changed
                    return;
                }

                var card = await _store.GetCardAsync(app.Id);
                if (!ReferenceEquals(_auth.CurrentUser, user) || _renderedUserId != user.Id) return;
                if (card is null || card.UserId != user.Id)
                {
                    await ReloadAsync();
                    return;
                }

                // Reuse every displayed instance; notify only the two rating properties.
                foreach (var item in _catalog.Concat(_library).Where(item => item.Id == app.Id))
                {
                    item.Rating = card.Entry.App.Rating;
                    item.RatingCount = card.Entry.App.RatingCount;
                }
                if (SelectedApp is { } selected && selected.Id == app.Id)
                {
                    selected.Rating = card.Entry.App.Rating;
                    selected.RatingCount = card.Entry.App.RatingCount;
                    UserRating = card.UserRating;
                }
                // Restore rating filters/order if the user left the details while saving.
                if (!IsDetailOpen) RefreshList();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Rating failed: {0}", ex.GetType().Name);
                if (ReferenceEquals(_auth.CurrentUser, user) && SelectedApp?.Id == app.Id)
                    ShowOwnedMessage("OwnedActionChanged", "RatingActionTitle");
            }
            finally
            {
                _operations.End(app.Id, operation);
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private bool CanActOn(App? app) => app is { IsOwned: true } && !_operations.IsBusy(app.Id)
            && _renderedUserId is Guid owner && _auth.CurrentUser?.Id == owner
            && _library.Concat(_catalog).Any(a => ReferenceEquals(a, app));

        private static string Text(string key) => (string)Application.Current.FindResource(key);

        private static bool ConfirmRemoval(string appName, StoreRemovalPreparation preparation)
        {
            var dialog = new ConfirmDialog(Text("OwnedRemoveTitle"), string.Empty,
                Text("OwnedRemoveButton"), isDanger: true) { Owner = Application.Current.MainWindow };
            dialog.SetEmphasizedMessage(Text(preparation.RequiresWarning ? "OwnedRemoveUnavailable" : "OwnedRemoveMessage"),
                appName, footer: Text("OwnedRemovePurchaseKept"));
            return dialog.ShowDialog() == true;
        }

        private static void ShowOwnedMessage(string key, string titleKey)
        {
            var dialog = new ConfirmDialog(Text(titleKey), Text(key), Text("OwnedOk"), showCancel: false)
                { Owner = Application.Current.MainWindow };
            dialog.ShowDialog();
        }

        private void UpdateInstallationDisplay(Guid appId, bool installing, double percent)
        {
            foreach (var item in _catalog.Concat(_library).Where(item => item.Id == appId).Distinct())
            {
                item.IsInstalling = installing;
                item.InstallationProgress = percent;
            }
            if (_selectedApp is { } selected && selected.Id == appId)
            {
                selected.IsInstalling = installing;
                selected.InstallationProgress = percent;
            }
        }

        private async Task RunOwnedActionAsync(App? app, string action)
        {
            if (!CanActOn(app) || _renderedUserId is not Guid owner || app is null) return;
            var titleKey = action switch
            {
                "open" => "OpenActionTitle",
                "install" => "InstallActionTitle",
                "remove" => "RemoveActionTitle",
                _ => "OwnedActionTitle"
            };
            if (_operations.TryBegin(app.Id, installing: action == "install") is not { } operation) return;
            bool refresh = true;
            if (operation.IsInstallation)
            {
                UpdateInstallationDisplay(app.Id, true, 0);
                _installationTimer.Start();
            }
            CommandManager.InvalidateRequerySuggested();
            try
            {
                if (action == "open")
                {
                    var result = await _store.OpenAsync(app.Id, owner);
                    refresh = result.Status != LocalInstallationStatus.Started;
                    if (refresh && _auth.CurrentUser?.Id == owner)
                        ShowOwnedMessage(result.Status switch
                        {
                            LocalInstallationStatus.MissingExecutable or LocalInstallationStatus.NotInstalled => "OwnedMissingExecutable",
                            LocalInstallationStatus.StartFailed => "OwnedStartFailed",
                            _ => "OwnedActionFailed"
                        }, titleKey);
                }
                else if (action == "install")
                {
                    try
                    {
                        var result = await _store.InstallAsync(app.Id, owner, operation, operation.CancellationToken);
                        operation.Finish(result.Status == StoreInstallStatus.Installed);
                        if (result.Status != StoreInstallStatus.Installed && _auth.CurrentUser?.Id == owner)
                            ShowOwnedMessage(result.Status == StoreInstallStatus.PackageUnavailable ? "OwnedInstallUnavailable" : "OwnedActionFailed", titleKey);
                    }
                    catch (OperationCanceledException) when (operation.CancellationToken.IsCancellationRequested || _auth.CurrentUser?.Id != owner)
                    {
                        // Only the matching installation is cancelled; the purchase remains.
                    }
                    finally
                    {
                        operation.Finish(false);
                        CommandManager.InvalidateRequerySuggested();
                    }
                }
                else if (action == "remove")
                {
                    var preparation = await _store.PrepareRemovalAsync(app.Id, owner);
                    if (preparation is null) { if (_auth.CurrentUser?.Id == owner) ShowOwnedMessage("OwnedActionChanged", titleKey); return; }
                    while (_auth.CurrentUser?.Id == owner && ConfirmRemoval(app.FullName, preparation))
                    {
                        if (_auth.CurrentUser?.Id != owner) return;
                        var result = await _store.ConfirmRemovalAsync(preparation);
                        if (result.NewConfirmation is { } changed) { preparation = changed; continue; }
                        if (result.Result?.Status != LocalInstallationStatus.Removed && _auth.CurrentUser?.Id == owner)
                            ShowOwnedMessage(result.Result?.Status == LocalInstallationStatus.InUse ? "OwnedRemoveInUse" : "OwnedActionChanged", titleKey);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning("Owned store action failed: {0}", ex.GetType().Name);
                if (_auth.CurrentUser?.Id == owner) ShowOwnedMessage("OwnedActionChanged", titleKey);
            }
            finally
            {
                try { if (refresh) await ReloadAsync(); }
                finally
                {
                    _operations.End(app.Id, operation);
                    if (operation.IsInstallation)
                    {
                        UpdateInstallationDisplay(app.Id, false, 0);
                        if (!_operations.Installations.Any()) _installationTimer.Stop();
                    }
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public void Reload() => _ = ReloadAsync();

        public async System.Threading.Tasks.Task ReloadAsync()
        {
            int revision = ++_revision;
            try
            {
                var snapshot = await _store.GetSnapshotAsync();
                if (revision != _revision) return;
                if (snapshot.UserId != _auth.CurrentUser?.Id) throw new UnauthorizedAccessException();
                App FromEntry(StoreAppEntry entry)
                {
                    entry.App.IsOwned = entry.IsOwned;
                    entry.App.CanPurchase = entry.CanBuy;
                    entry.App.IsDownloaded = entry.CanOpen;
                    entry.App.CanOpenOwned = entry.CanOpen;
                    entry.App.CanInstallOwned = entry.CanInstall;
                    entry.App.CanRemoveOwned = entry.CanRemove;
                    entry.App.ShowOpenOwned = entry.IsOwned && entry.InstallationStatus is LocalInstallationStatus.Ready or LocalInstallationStatus.MissingExecutable;
                    entry.App.ShowInstallOwned = entry.IsOwned && entry.InstallationStatus == LocalInstallationStatus.NotInstalled;
                    if (_operations.Installation(entry.App.Id) is { } installation)
                    {
                        entry.App.IsInstalling = true;
                        entry.App.InstallationProgress = installation.Percent;
                    }
                    return entry.App;
                }
                _catalog = snapshot.Catalog.Select(FromEntry).ToArray();
                _library = snapshot.Library.Select(FromEntry).ToArray();
                _renderedUserId = snapshot.UserId;
                InstallationStorageUnavailable = snapshot.InstallationStorageUnavailable;
                _loadFailed = false;
            }
            catch (Exception ex)
            {
                if (revision != _revision) return;
                Trace.TraceError("Store snapshot failed: {0}", ex.GetType().Name);
                _catalog = _library = Array.Empty<App>();
                _renderedUserId = null;
                InstallationStorageUnavailable = false;
                _loadFailed = true;
            }
            if (_selectedApp is { } selected)
            {
                _selectedApp = _library.Concat(_catalog).FirstOrDefault(a => a.Id == selected.Id);
                if (_selectedApp == null) IsDetailOpen = false;
                OnPropertyChanged(nameof(SelectedApp));
            }
            OnPropertyChanged(nameof(LoadFailed));
            LoadFeatured();
            RefreshList();
            OnPropertyChanged(nameof(TotalCount));
            OnPropertyChanged(nameof(DownloadedCount));
            CommandManager.InvalidateRequerySuggested();
        }

        // ── private helpers ──────────────────────────────────────────────────

        private void LoadFeatured() =>
            FeaturedApps = new ObservableCollection<App>(
                _catalog.Where(a => a.IsFeatured && a.IsInStock)
            );

        public bool IsLibraryViewOpen => _selectedCategory == "Installed";
        public bool IsCatalogListVisible => _selectedCategory is not ("Installed" or "Categories");

        public sealed record LibrarySection(string Title, App[] Apps)
        {
            public bool IsEmpty => Apps.Length == 0;
        }

        public ObservableCollection<LibrarySection> LibrarySections { get; } = new();

        private void BuildLibrarySections()
        {
            LibrarySections.Clear();
            if (LoadFailed) return;

            var source = string.IsNullOrWhiteSpace(_searchQuery)
                ? _library.AsEnumerable()
                : SearchFilter(_library, _searchQuery.ToLowerInvariant());
            var owned = source.OrderBy(app => app.FullName).ThenBy(app => app.Id).ToArray();

            LibrarySections.Add(new(Text("LibraryPurchasedSection"),
                owned.Where(app => app.CanInstallOwned && !app.CanOpenOwned).ToArray()));
            LibrarySections.Add(new(Text("LibraryInstalledSection"),
                owned.Where(app => app.CanOpenOwned).ToArray()));
            LibrarySections.Add(new(Text("LibraryUnavailableSection"),
                owned.Where(app => !app.CanOpenOwned && !app.CanInstallOwned).ToArray()));
        }

        private void RefreshList()
        {
            OnPropertyChanged(nameof(IsLibraryViewOpen));
            OnPropertyChanged(nameof(IsCatalogListVisible));
            OnPropertyChanged(nameof(IsCategoriesViewOpen));

            if (IsCatalogListVisible)
            {
                var query = BuildQuery();
                // Одна дополнительная строка нужна только для кнопки «Показать ещё».
                var page = new ObservableCollection<App>(_showAllApps ? query : query.Take(InitialVisibleCount + 1));
                HasMoreApps = !_showAllApps && page.Count > InitialVisibleCount;
                if (HasMoreApps)
                    page.RemoveAt(InitialVisibleCount);
                Apps = page;
            }
            else
            {
                if (IsLibraryViewOpen)
                    BuildLibrarySections();
                else
                    BuildCategoriesView();
                HasMoreApps = false;
                Apps = new ObservableCollection<App>();
            }

            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(IsFeaturedVisible));
        }

        /// <summary>Поиск по названию, разработчику, категории и тегам.</summary>
        private static IEnumerable<App> SearchFilter(IEnumerable<App> all, string q)
        {
            return all.Where(a =>
                a.ShortName.ToLowerInvariant().Contains(q)
                || a.FullName.ToLowerInvariant().Contains(q)
                || a.Developer.ToLowerInvariant().Contains(q)
                || a.Category.ToLowerInvariant().Contains(q)
                || a.Tags.Any(t => t.ToLowerInvariant().Contains(q))
            );
        }

        /// <summary>Верхняя граница фильтра цены из настроек (appsettings.json).</summary>
        private static decimal MaxPriceBound => AppStore.Core.Configuration.Settings.Instance.MaxPriceFilter;

        // ── categories screen ───────────────────────────────────────────────

        public bool IsCategoriesViewOpen => _selectedCategory == "Categories" && !IsDetailOpen;

        public ObservableCollection<CategoryItem> CategoriesView { get; } = new();

        public sealed record CategoryItem(string Name, string LocalizedName, int Count, IReadOnlyList<App> PreviewApps);

        private void BuildCategoriesView()
        {
            CategoriesView.Clear();
            if (LoadFailed) return;

            var appsByCategory = _catalog.ToLookup(a => a.Category);
            var names = CatalogCategory.AvailableNames
                .Concat(appsByCategory.Select(g => g.Key))
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct();

            var categories = names.Select(name =>
            {
                var apps = appsByCategory[name].OrderBy(a => a.FullName).ThenBy(a => a.Id).ToArray();
                return new CategoryItem(name, LocalizeCategory(name) ?? name, apps.Length, apps.Take(3).ToArray());
            }).OrderBy(c => c.LocalizedName);

            foreach (var category in categories)
                CategoriesView.Add(category);
        }

        private IEnumerable<App> BuildQuery()
        {
            IEnumerable<App> all = _catalog;
            if (_downloadedOnly)
                all = all.Where(a => a.IsDownloaded);

            if (_maxPrice < MaxPriceBound)
                all = all.Where(a => a.FinalPrice <= _maxPrice);

            if (_minRating > 0)
                all = all.Where(a => a.Rating >= _minRating);

            // Search narrows the result set but keeps the selected ordering.
            if (!string.IsNullOrWhiteSpace(_searchQuery))
            {
                var q = _searchQuery.ToLowerInvariant();
                all = SearchFilter(all, q);
            }

            // Библиотека и сетка категорий обрабатываются отдельно в RefreshList.
            if (_selectedCategory != "Discover")
                all = all.Where(a => a.Category == _selectedCategory);

            return AppOrdering.Apply(all, _sortBy);
        }

        /// <summary>
        /// Сохранить настройки интерфейса в профиле, если пользователь авторизован.
        /// Ошибки записи не должны ломать работу интерфейса.
        /// </summary>
        private void TryPersistPreferences(string? language, string? theme)
        {
            try
            {
                var user = _auth?.CurrentUser;
                if (user == null)
                    return;

                _auth!.UpdatePreferences(
                    language ?? user.Language,
                    theme ?? user.Theme);
            }
            catch
            {
                // профиль мог быть ещё не сохранён в базу — не критично
            }
        }

        private void SwitchLanguage(string lang)
        {
            _localization.SetLanguage(lang);
            CurrentLanguage = lang;

            // Заголовок страницы и категории пересчитываются под новый язык.
            OnPropertyChanged(nameof(SelectedCategoryLabel));
            OnPropertyChanged(nameof(IsFeaturedVisible));

            TryPersistPreferences(lang, null);
            // Rebuild collections so converters re-evaluate with new currency/labels
            Reload();
        }

        /// <summary>Прочитать оценку текущего пользователя для выбранного приложения.</summary>
        private void LoadUserRating()
        {
            if (_selectedApp == null || _auth.CurrentUser == null)
            {
                UserRating = null;
                return;
            }

            UserRating = _repo.GetUserRating(_selectedApp.Id);
        }


    }
}
