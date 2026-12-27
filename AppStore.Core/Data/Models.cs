using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations.Schema;
using Project.Services;

namespace AppStore.Core.Data
{
    /// <summary>
    /// Модель приложения в каталоге.
    /// Реализует интерфейс IApp для привязки к UI.
    /// </summary>
    public class App : IApp, INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        /// <summary>Уникальный идентификатор приложения.</summary>
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Краткое название (для списков).</summary>
        public string ShortName { get; set; } = string.Empty;

        /// <summary>Полное название приложения.</summary>
        public string FullName { get; set; } = string.Empty;

        /// <summary>Описание приложения (русский текст — legacy/canonical).</summary>
        public string Description { get; set; } = string.Empty;

        /// <summary>
        /// Описание приложения на английском. NULL/пусто для старых записей —
        /// тогда берётся Description (см. GetDescriptionByLang).
        /// </summary>
        public string? DescriptionEn { get; set; }

        /// <summary>Разработчик/издатель (наименование из справочника developers).</summary>
        [NotMapped]
        public string Developer { get; set; } = string.Empty;

        /// <summary>Ссылка на справочник организаций-разработчиков.</summary>
        public Guid? DeveloperId { get; set; }

        /// <summary>Категория (Design, Productivity, Games, Development, Media, Social, Education, Finance, Health, Utilities).</summary>
        [NotMapped]
        public string Category { get; set; } = string.Empty;

        /// <summary>Ссылка на справочник категорий.</summary>
        public Guid? CategoryId { get; set; }

        /// <summary>Рейтинг (0.0 - 5.0).</summary>
        public double Rating
        {
            get => _rating;
            set
            {
                if (_rating.Equals(value)) return;
                _rating = value;
                PropertyChanged?.Invoke(this, new(nameof(Rating)));
            }
        }
        private double _rating;

        /// <summary>Количество оценок.</summary>
        public int RatingCount
        {
            get => _ratingCount;
            set
            {
                if (_ratingCount == value) return;
                _ratingCount = value;
                PropertyChanged?.Invoke(this, new(nameof(RatingCount)));
            }
        }
        private int _ratingCount;

        /// <summary>Цена в виртуальных долларах.</summary>
        public decimal Price { get; set; }

        /// <summary>Версия приложения.</summary>
        public string Version { get; set; } = string.Empty;

        /// <summary>Размер в МБ.</summary>
        public double SizeMB { get; set; }

        /// <summary>Страна происхождения (ISO код).</summary>
        [NotMapped]
        public string Country { get; set; } = string.Empty;

        /// <summary>
        /// Ссылка на справочник стран. Не хранится: страна приложения совпадает
        /// со страной разработчика и берётся из таблицы developers.
        /// </summary>
        [NotMapped]
        public Guid? CountryId { get; set; }

        /// <summary>Возрастной рейтинг (4+, 9+, 12+, 17+).</summary>
        [NotMapped]
        public string AgeRating { get; set; } = "4+";

        /// <summary>Ссылка на справочник возрастных маркировок.</summary>
        public Guid? AgeRatingId { get; set; }

        /// <summary>Акцентный цвет (HEX).</summary>
        public string Color { get; set; } = "#007AFF";

        /// <summary>Помечено как рекомендуемое (Featured).</summary>
        public bool IsFeatured { get; set; }

        /// <summary>Установлено ли у текущего пользователя.</summary>
        public bool IsDownloaded { get; set; }

        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool IsOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool CanPurchase { get; set; }

        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool CanOpenOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool CanInstallOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool CanRemoveOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool ShowOpenOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool ShowInstallOwned { get; set; }
        [NotMapped, System.Text.Json.Serialization.JsonIgnore]
        public bool ShowUnavailableOwned => IsOwned && !ShowOpenOwned && !ShowInstallOwned;

        private bool _isInstalling;
        [NotMapped, System.Text.Json.Serialization.JsonIgnore, Newtonsoft.Json.JsonIgnore]
        public bool IsInstalling
        {
            get => _isInstalling;
            set
            {
                if (_isInstalling == value) return;
                _isInstalling = value;
                PropertyChanged?.Invoke(this, new(nameof(IsInstalling)));
            }
        }

        private double _installationProgress;
        [NotMapped, System.Text.Json.Serialization.JsonIgnore, Newtonsoft.Json.JsonIgnore]
        public double InstallationProgress
        {
            get => _installationProgress;
            set
            {
                if (_installationProgress == value) return;
                _installationProgress = value;
                PropertyChanged?.Invoke(this, new(nameof(InstallationProgress)));
            }
        }

        /// <summary>Доступно ли для установки.</summary>
        public bool IsInStock { get; set; } = true;

        /// <summary>Счётчик скачиваний.</summary>
        public int DownloadCount { get; set; }

        /// <summary>Процент скидки (null = нет скидки).</summary>
        public decimal? DiscountPercent { get; set; }

        /// <summary>Дата релиза.</summary>
        public DateTime ReleaseDate { get; set; }

        /// <summary>Теги для фильтрации и поиска (из справочника tags).</summary>
        [NotMapped]
        public List<string> Tags { get; set; } = new();

        /// <summary>Ссылки на справочник тегов (связь «многие ко многим»).</summary>
        [NotMapped]
        public List<Guid> TagIds { get; set; } = new();

        /// <summary>
        /// Итоговая цена с учётом скидки.
        /// </summary>
        public decimal FinalPrice => StorePricing.FinalPrice(Price, DiscountPercent);

        /// <summary>
        /// Описание для указанного языка интерфейса ("en", "ru" и т.п.).
        /// Английский берётся из DescriptionEn, когда он непустой; для старых
        /// записей (DescriptionEn = null/пусто) и остальных языков — Description.
        /// </summary>
        public string GetDescriptionByLang(string? lang) =>
            lang == "en" && !string.IsNullOrWhiteSpace(DescriptionEn) ? DescriptionEn! : Description;
    }

    /// <summary>
    /// Модель пользователя системы.
    /// </summary>
    public class User : IUser
    {
        internal const decimal StartingBalance = 300m;

        /// <summary>Уникальный идентификатор пользователя.</summary>
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Логин (уникальный).</summary>
        public string Login { get; set; } = string.Empty;

        /// <summary>Хеш пароля (BCrypt или SHA-256 legacy).</summary>
        public string PasswordHash { get; set; } = string.Empty;

        /// <summary>Профиль пользователя (персональные данные и настройки).</summary>
        [NotMapped]
        [System.Text.Json.Serialization.JsonIgnore]
        public UserProfile? Profile { get; set; }

        /// <summary>Внутренняя ссылка на строку профиля в базе данных.</summary>
        public Guid? ProfileId { get; set; }

        private UserProfile EnsureProfile() =>
            Profile ??= new UserProfile { UserId = Id };

        /// <summary>Имя пользователя (хранится в профиле).</summary>
        [NotMapped]
        public string? FirstName
        {
            get => Profile?.FirstName;
            set => EnsureProfile().FirstName = value;
        }

        /// <summary>Фамилия пользователя (хранится в профиле).</summary>
        [NotMapped]
        public string? LastName
        {
            get => Profile?.LastName;
            set => EnsureProfile().LastName = value;
        }

        /// <summary>Email пользователя (хранится в профиле).</summary>
        [NotMapped]
        public string? Email
        {
            get => Profile?.Email;
            set => EnsureProfile().Email = value;
        }

        /// <summary>Роль: User или Admin.</summary>
        public UserRole Role { get; set; } = UserRole.User;

        /// <summary>Баланс в виртуальных долларах.</summary>
        public decimal Balance { get; set; }

        /// <summary>Цвет аватара (HEX, хранится в профиле).</summary>
        [NotMapped]
        public string AvatarColor
        {
            get => Profile?.AvatarColor ?? "#007AFF";
            set => EnsureProfile().AvatarColor = value;
        }

        /// <summary>Язык интерфейса пользователя (хранится в профиле).</summary>
        [NotMapped]
        public string Language
        {
            get => Profile?.Language ?? "ru";
            set => EnsureProfile().Language = value;
        }

        /// <summary>Тема оформления пользователя (хранится в профиле).</summary>
        [NotMapped]
        public string Theme
        {
            get => Profile?.Theme ?? "light";
            set => EnsureProfile().Theme = value;
        }

        /// <summary>Первая буква логина для аватара.</summary>
        public string AvatarLetter =>
            string.IsNullOrEmpty(Login) ? "?" : Login[0].ToString().ToUpper();
    }

    /// <summary>
    /// Профиль пользователя: персональные данные и настройки интерфейса,
    /// отделённые от учётных данных (логин, хеш пароля, роль).
    /// </summary>
    public class UserProfile
    {
        public Guid Id { get; set; } = Guid.NewGuid();

        /// <summary>Ссылка на учётную запись (один к одному).</summary>
        public Guid UserId { get; set; }

        /// <summary>Имя.</summary>
        public string? FirstName { get; set; }

        /// <summary>Фамилия.</summary>
        public string? LastName { get; set; }

        /// <summary>Адрес электронной почты.</summary>
        public string? Email { get; set; }

        /// <summary>Цвет аватара (HEX).</summary>
        public string AvatarColor { get; set; } = "#007AFF";

        /// <summary>Язык интерфейса: ru или en.</summary>
        public string Language { get; set; } = "ru";

        /// <summary>Тема оформления: light или dark.</summary>
        public string Theme { get; set; } = "light";
    }

    /// <summary>
    /// Связь пользователь-приложение (установка/покупка).
    /// </summary>
    public class UsersApps : IUsersApps
    {
        /// <summary>ID пользователя.</summary>
        public Guid UserId { get; set; }

        /// <summary>ID приложения.</summary>
        public Guid AppId { get; set; }

        /// <summary>Дата установки/покупки.</summary>
        public DateTime InstalledAt { get; set; } = DateTime.Now;
    }

    /// <summary>Право пользователя на приложение, независимо от установки.</summary>
    public class Purchase
    {
        public Guid UserId { get; set; }
        public Guid AppId { get; set; }
        public decimal PricePaid { get; set; }

        /// <summary>Время покупки в UTC; если не задано, его проставит БД.</summary>
        public DateTime PurchasedAt { get; set; }
    }

    /// <summary>Метаданные единственного ZIP-пакета карточки.</summary>
    public class AppPackage
    {
        public Guid AppId { get; set; }
        public long ZipSizeBytes { get; set; }
        public long UnpackedSizeBytes { get; set; }
        public string PayloadSha256 { get; set; } = string.Empty;

        /// <summary>Относительный путь до EXE в распакованном пакете.</summary>
        public string EntryExePath { get; set; } = string.Empty;
    }

    /// <summary>
    /// Оценка приложения пользователем (APP-003).
    /// Одна оценка на пару пользователь-приложение; повторная оценка заменяет прежнюю.
    /// </summary>
    public class AppRating
    {
        /// <summary>ID пользователя, поставившего оценку.</summary>
        public Guid UserId { get; set; }

        /// <summary>ID оценённого приложения.</summary>
        public Guid AppId { get; set; }

        /// <summary>Оценка от 1 до 5.</summary>
        public int Value { get; set; }

        /// <summary>Когда оценка поставлена или изменена (UTC).</summary>
        public DateTime RatedAt { get; set; } = DateTime.Now;
    }
}
