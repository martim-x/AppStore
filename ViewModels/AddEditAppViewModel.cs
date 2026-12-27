using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using Project.Commands;
using Project.Services.Packages;
using Project.Services;
using AppStore.Core.Data;

namespace Project.ViewModels
{
    public class AddEditAppViewModel : ViewModelBase
    {
        private readonly IPackagePublicationService _publication;
        private readonly IAuthService _auth;
        private readonly PackageArchiveService _archive = new();
        private App _app = null!;
        private bool _isEditMode;
        private AppPackage? _publishedPackage;
        private bool _packageLookupFailed;
        private string? _sourceZipPath;
        private PackageArchiveResult? _checkedZip;
        private CancellationTokenSource? _zipCheck;
        private string? _selectedExecutable;
        private string? _archiveErrorKey;
        private string? _saveErrorKey;
        private bool _isSaving;
        private string _tagsText = string.Empty;

        public App App
        {
            get => _app;
            set => SetField(ref _app, value);
        }
        public bool IsEditMode
        {
            get => _isEditMode;
            set => SetField(ref _isEditMode, value);
        }

        public bool IsSaving
        {
            get => _isSaving;
            private set
            {
                if (!SetField(ref _isSaving, value)) return;
                OnPropertyChanged(nameof(CanChooseArchive));
                CommandManager.InvalidateRequerySuggested();
            }
        }

        public bool CanChooseArchive => !IsSaving && !_packageLookupFailed && _auth.IsAdmin;
        public bool HasPublishedPackage => _publishedPackage != null;
        public bool IsCheckingArchive => _zipCheck != null;
        public bool HasArchiveSelection => _sourceZipPath != null;
        public string? ZipFileName => Path.GetFileName(_sourceZipPath);
        public long? ZipSizeBytes => HasArchiveSelection ? _checkedZip?.ZipSizeBytes : _publishedPackage?.ZipSizeBytes;
        public IReadOnlyList<string> ExecutablePaths => _checkedZip?.ExecutablePaths ?? Array.Empty<string>();
        public bool RequiresExecutableSelection => _checkedZip?.RequiresExecutableSelection == true;
        public string? FixedEntryExePath => HasArchiveSelection ? _checkedZip?.EntryExePath : _publishedPackage?.EntryExePath;

        public string? SelectedExecutable
        {
            get => _selectedExecutable;
            set
            {
                if (SetField(ref _selectedExecutable, value)) CommandManager.InvalidateRequerySuggested();
            }
        }

        public string? ArchiveErrorKey
        {
            get => _archiveErrorKey;
            private set => SetField(ref _archiveErrorKey, value);
        }

        public string? SaveErrorKey
        {
            get => _saveErrorKey;
            private set => SetField(ref _saveErrorKey, value);
        }

        public ObservableCollection<string> AvailableCategories { get; } =
            new(CatalogCategory.AvailableNames);

        public ICommand SaveCommand { get; }
        public Func<bool>? ValidateForm { get; set; }
        public ICommand CancelCommand { get; }
        public Action? OnSaved { get; set; }
        public Action? OnCancelled { get; set; }
        public Func<bool>? ConfirmReplacement { get; set; }

        /// <summary>Preserve the editable text; normalize tags only when the form is saved.</summary>
        public string TagsText
        {
            get => _tagsText;
            set => SetField(ref _tagsText, value ?? string.Empty);
        }

        public AddEditAppViewModel(IPackagePublicationService publication, IAuthService auth)
        {
            _publication = publication;
            _auth = auth;
            App = new App { ReleaseDate = DateTime.Now };
            SaveCommand = new AsyncRelayCommand(SaveAsync, CanSave, ReportSaveError);
            CancelCommand = new RelayCommand(() => { if (!IsSaving) OnCancelled?.Invoke(); }, () => !IsSaving);

        }

        public void LoadExisting(App? existing)
        {
            CancelArchiveCheck();
            _sourceZipPath = null;
            _checkedZip = null;
            _publishedPackage = null;
            _packageLookupFailed = false;
            ArchiveErrorKey = SaveErrorKey = null;
            App = existing == null ? new App { ReleaseDate = DateTime.Now } : Clone(existing);
            IsEditMode = existing != null;
            if (existing != null)
            {
                try
                {
                    _publishedPackage = _publication.GetPackage(existing.Id);
                }
                catch (Exception ex)
                {
                    Trace.TraceError("Cannot read published package metadata: {0}", ex);
                    _packageLookupFailed = true;
                    SaveErrorKey = "PackageMetadataError";
                }
            }
            RefreshArchiveState();
            TagsText = string.Join("; ", App.Tags);
        }

        public async Task SelectZipAsync(string zipPath)
        {
            if (!CanChooseArchive) return;

            CancelArchiveCheck();
            using var check = new CancellationTokenSource();
            _zipCheck = check;
            _sourceZipPath = zipPath;
            _checkedZip = null;
            ArchiveErrorKey = SaveErrorKey = null;
            RefreshArchiveState();
            try
            {
                if (!string.Equals(Path.GetExtension(zipPath), ".zip", StringComparison.OrdinalIgnoreCase))
                {
                    ArchiveErrorKey = "PackageInvalidZip";
                    return;
                }

                // Reading the central directory starts synchronously, so start the entire check off the dispatcher.
                var result = await Task.Run(() => _archive.CheckZipAsync(zipPath, check.Token), check.Token);
                if (ReferenceEquals(_zipCheck, check)) _checkedZip = result;
            }
            catch (OperationCanceledException) when (check.IsCancellationRequested) { }
            catch (PackageValidationException ex)
            {
                if (ReferenceEquals(_zipCheck, check)) ArchiveErrorKey = ArchiveErrorResource(ex.Error);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                if (ReferenceEquals(_zipCheck, check)) ArchiveErrorKey = "PackageReadError";
            }
            finally
            {
                // A new selection, clearing the selection, or closing the window invalidates this result.
                if (ReferenceEquals(_zipCheck, check))
                {
                    _zipCheck = null;
                    RefreshArchiveState();
                }
            }
        }

        public void ClearZipSelection()
        {
            if (!CanChooseArchive) return;
            CancelArchiveCheck();
            _sourceZipPath = null;
            _checkedZip = null;
            ArchiveErrorKey = SaveErrorKey = null;
            RefreshArchiveState();
        }

        internal void CancelArchiveCheck()
        {
            var check = _zipCheck;
            _zipCheck = null;
            check?.Cancel();
        }

        private void RefreshArchiveState()
        {
            OnPropertyChanged(nameof(CanChooseArchive));
            OnPropertyChanged(nameof(HasPublishedPackage));
            OnPropertyChanged(nameof(IsCheckingArchive));
            OnPropertyChanged(nameof(HasArchiveSelection));
            OnPropertyChanged(nameof(ZipFileName));
            OnPropertyChanged(nameof(ZipSizeBytes));
            OnPropertyChanged(nameof(ExecutablePaths));
            OnPropertyChanged(nameof(RequiresExecutableSelection));
            SelectedExecutable = _checkedZip?.EntryExePath;
            OnPropertyChanged(nameof(FixedEntryExePath));
            CommandManager.InvalidateRequerySuggested();
        }

        private string? EntryExePath => FixedEntryExePath ?? SelectedExecutable;

        private bool CanSave() => _auth.IsAdmin && !IsSaving && !IsCheckingArchive && !_packageLookupFailed &&
            (HasArchiveSelection
                ? _checkedZip is { ZipSizeBytes: > 0 } && ExecutablePaths.Contains(EntryExePath, StringComparer.Ordinal)
                : IsEditMode && HasPublishedPackage);

        private async Task SaveAsync()
        {
            if (!CanSave()) return;
            SaveErrorKey = null;
            if (ValidateForm?.Invoke() == false || string.IsNullOrWhiteSpace(App.ShortName)) return;
            var app = Clone(App); // A service failure must not overwrite edits or IDs in the open form.
            app.Tags = ValidationService.ParseTags(TagsText);
            if (ZipSizeBytes is long bytes) app.SizeMB = bytes / (1024d * 1024d);
            if (!double.IsFinite(app.SizeMB) || app.SizeMB <= 0)
            {
                SaveErrorKey = "FieldPositiveSize";
                return;
            }

            var admin = _auth.CurrentUser;
            var expectedPackage = _publishedPackage;
            var zipPath = _sourceZipPath;
            var entryExe = EntryExePath;
            if (zipPath != null && expectedPackage != null)
            {
                if (ConfirmReplacement?.Invoke() != true ||
                    !ReferenceEquals(_auth.CurrentUser, admin) || !_auth.IsAdmin ||
                    App.Id != app.Id || _sourceZipPath != zipPath || EntryExePath != entryExe)
                    return;
            }

            IsSaving = true;
            try
            {
                if (zipPath != null && expectedPackage != null)
                    await _publication.ReplaceAsync(app, zipPath, entryExe!, expectedPackage);
                else if (zipPath != null)
                    await _publication.PublishAsync(app, IsEditMode, zipPath, entryExe!);
                else
                    await _publication.UpdateMetadataAsync(app, expectedPackage!);
            }
            catch (Exception ex)
            {
                ReportSaveError(ex);
                return;
            }
            finally
            {
                IsSaving = false;
            }
            OnSaved?.Invoke();
        }

        private void ReportSaveError(Exception ex)
        {
            Trace.TraceError("Cannot save app: {0}", ex);
            SaveErrorKey = ex is PackageValidationException validation
                ? ArchiveErrorResource(validation.Error)
                : "PackageSaveError";
        }

        private static string ArchiveErrorResource(PackageValidationError error) => error switch
        {
            PackageValidationError.MissingExecutable => "PackageMissingExecutable",
            PackageValidationError.UnsafePath or PackageValidationError.PathConflict => "PackageUnsafePath",
            PackageValidationError.EmptyPayload => "PackageEmpty",
            PackageValidationError.EntryLimit or PackageValidationError.SizeLimit => "PackageLimitExceeded",
            PackageValidationError.SizeMismatch or PackageValidationError.PayloadHashMismatch => "PackageChanged",
            _ => "PackageInvalidZip",
        };

        private static App Clone(App s) =>
            new()
            {
                Id = s.Id,
                ShortName = s.ShortName,
                FullName = s.FullName,
                Description = s.Description,
                DescriptionEn = s.DescriptionEn,
                Developer = s.Developer,
                Category = s.Category,
                Rating = s.Rating,
                RatingCount = s.RatingCount,
                Price = s.Price,
                Version = s.Version,
                SizeMB = s.SizeMB,
                Country = s.Country,
                AgeRating = s.AgeRating,
                Color = s.Color,
                IsFeatured = s.IsFeatured,
                IsDownloaded = s.IsDownloaded,
                IsInStock = s.IsInStock,
                DownloadCount = s.DownloadCount,
                DiscountPercent = s.DiscountPercent,
                ReleaseDate = s.ReleaseDate,
                Tags = new(s.Tags),
            };
    }
}
