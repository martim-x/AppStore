using System;
using System.Collections.Generic;
using Project.Services;

namespace AppStore.Core.Data
{
    /// <summary>
    /// Абстрактный базовый репозиторий.
    /// Реализует IRepository — все методы abstract, подклассы ОБЯЗАНЫ их override-нуть.
    /// Содержит общие Seed-данные и HashPassword — дублирование устранено.
    /// </summary>
    public abstract class BaseRepository : IRepository
    {
        public abstract void SetCurrentUser(Guid? userId);

        // ── Абстрактные методы — Apps ───────────────────────────────────────────

        public abstract List<App> GetAllApps();
        public abstract App? GetAppById(Guid id);
        public abstract void AddApp(App app);
        public abstract void UpdateApp(App app);
        public abstract void DeleteApp(Guid id);
        public abstract void DownloadApp(Guid id);
        public abstract void UninstallApp(Guid id);
        public abstract void RestoreDefaults();

        // ── Абстрактные методы — Users ──────────────────────────────────────────

        public abstract List<User> GetAllUsers();
        public abstract User? GetUserByLogin(string login);
        public abstract void AddUser(User user);
        public abstract void UpdateUser(User user);

        // ── Абстрактные методы — Ratings (APP-003) ──────────────────────────────

        public abstract int? GetUserRating(Guid appId);
        public abstract void RateApp(Guid appId, int value);

        // ── Общие утилиты ────────────────────────────────────────────────────────

        /// <summary>
        /// Хеширует пароль через BCrypt (work factor 12). Используется для seed-данных.
        /// </summary>
        protected static string HashPassword(string password) =>
            new BCryptHasher().HashPassword(password);

        protected static DateTime Utc(int year, int month, int day) =>
            DateTime.SpecifyKind(new DateTime(year, month, day), DateTimeKind.Unspecified);

        // ── Seed — Apps ──────────────────────────────────────────────────────────

        protected static List<App> SeedApps() =>
            new()
            {
                new App
                {
                    Id = Guid.Parse("e7b8991e-9449-40d0-a576-c43a7a761a70"),
                    ShortName = "Figma",
                    FullName = "Figma – Design & Prototype",
                    Description =
                        "Figma помогает командам совместно проектировать интерфейсы и создавать интерактивные прототипы.",
                    DescriptionEn =
                        "Figma is a collaborative design tool for creating interfaces and interactive prototypes.",
                    Developer = "Figma, Inc.",
                    Category = "Design",
                    Price = 0,
                    Version = "116.7.0",
                    SizeMB = 186.3,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#F24E1E",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 5200000,
                    ReleaseDate = Utc(2016, 9, 27),
                    Tags = new() { "Design", "Prototyping", "Collaboration", "UI" },
                },
                new App
                {
                    Id = Guid.Parse("60f93d8d-8fcf-42eb-a54d-0fd84e16602a"),
                    ShortName = "Slack",
                    FullName = "Slack – Business Communication",
                    Description =
                        "Slack объединяет рабочие обсуждения, файлы и нужную команде информацию в одном месте.",
                    DescriptionEn =
                        "Slack brings team conversations, shared files, and work tools together in one place.",
                    Developer = "Slack Technologies, LLC",
                    Category = "Productivity",
                    Price = 0,
                    Version = "4.35.126",
                    SizeMB = 271.4,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#4A154B",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 12000000,
                    ReleaseDate = Utc(2013, 8, 14),
                    Tags = new() { "Messaging", "Teams", "Productivity", "Business" },
                },
                new App
                {
                    Id = Guid.Parse("c1b8015f-1bc0-4b78-8112-ce391eceee54"),
                    ShortName = "Xcode",
                    FullName = "Xcode – Apple Developer IDE",
                    Description =
                        "Xcode предоставляет инструменты для разработки приложений Apple для macOS, iOS, watchOS и tvOS.",
                    DescriptionEn =
                        "Xcode is Apple's development environment for building apps for its platforms.",
                    Developer = "Apple",
                    Category = "Development",
                    Price = 0,
                    Version = "15.3",
                    SizeMB = 12800,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#1575F9",
                    IsFeatured = false,
                    IsInStock = true,
                    DownloadCount = 8000000,
                    ReleaseDate = Utc(2003, 10, 24),
                    Tags = new() { "IDE", "Apple", "Swift", "Development" },
                },
                new App
                {
                    Id = Guid.Parse("ecb14f17-0ea4-41ff-a59d-7c6a2a409004"),
                    ShortName = "Photoshop",
                    FullName = "Adobe Photoshop",
                    Description =
                        "Adobe Photoshop предназначен для редактирования растровых изображений и создания цифровой графики.",
                    DescriptionEn =
                        "Adobe Photoshop is an image editor for photo retouching and digital artwork.",
                    Developer = "Adobe Inc.",
                    Category = "Design",
                    Price = 54.99m,
                    Version = "25.5",
                    SizeMB = 3200,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#31A8FF",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 9500000,
                    DiscountPercent = 20,
                    ReleaseDate = Utc(1990, 2, 19),
                    Tags = new() { "Design", "Photo Editing", "Creative", "Adobe" },
                },
                new App
                {
                    Id = Guid.Parse("1e3b0e67-c70d-47ff-ba5b-f65540239a9f"),
                    ShortName = "Notion",
                    FullName = "Notion – Notes & Workspace",
                    Description =
                        "Notion объединяет заметки, задачи, базы знаний и документы в одном рабочем пространстве.",
                    DescriptionEn =
                        "Notion organizes notes, tasks, documents, and team knowledge in one workspace.",
                    Developer = "Notion Labs, Inc.",
                    Category = "Productivity",
                    Price = 0,
                    Version = "3.0.1",
                    SizeMB = 142.8,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#000000",
                    IsFeatured = false,
                    IsInStock = true,
                    DownloadCount = 7800000,
                    ReleaseDate = Utc(2016, 6, 1),
                    Tags = new() { "Notes", "Productivity", "Wiki", "Database" },
                },
                new App
                {
                    Id = Guid.Parse("63ad3a22-fc71-4724-a8a9-5101e15376b5"),
                    ShortName = "Discord",
                    FullName = "Discord – Talk, Chat & Hang Out",
                    Description = "Discord позволяет общаться в голосовых каналах, по видеосвязи и в текстовых чатах.",
                    DescriptionEn =
                        "Discord lets people communicate through voice, video, and text channels.",
                    Developer = "Discord Inc.",
                    Category = "Social",
                    Price = 0,
                    Version = "0.0.314",
                    SizeMB = 309.5,
                    Country = "US",
                    AgeRating = "17+",
                    Color = "#5865F2",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 20000000,
                    ReleaseDate = Utc(2015, 5, 13),
                    Tags = new() { "Chat", "Gaming", "Voice", "Social" },
                },
                new App
                {
                    Id = Guid.Parse("df07dc9b-e24b-44e3-9fb1-3144737547f0"),
                    ShortName = "VS Code",
                    FullName = "Visual Studio Code",
                    Description =
                        "Visual Studio Code представляет собой редактор исходного кода с поддержкой отладки и расширений.",
                    DescriptionEn =
                        "Visual Studio Code is a source code editor with debugging and extension support.",
                    Developer = "Microsoft Corporation",
                    Category = "Development",
                    Price = 0,
                    Version = "1.88.0",
                    SizeMB = 198.7,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#007ACC",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 25000000,
                    ReleaseDate = Utc(2015, 4, 29),
                    Tags = new() { "IDE", "Editor", "Development", "Microsoft" },
                },
                new App
                {
                    Id = Guid.Parse("e5ee2bdf-b6a8-4eab-8590-44ede8f7d678"),
                    ShortName = "Final Cut Pro",
                    FullName = "Final Cut Pro",
                    Description =
                        "Final Cut Pro предоставляет инструменты для монтажа и обработки видео на компьютерах Mac.",
                    DescriptionEn =
                        "Final Cut Pro is Apple's video editing software for Mac.",
                    Developer = "Apple",
                    Category = "Media",
                    Price = 299.99m,
                    Version = "10.7.0",
                    SizeMB = 3800,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#333333",
                    IsFeatured = false,
                    IsInStock = true,
                    DownloadCount = 2100000,
                    ReleaseDate = Utc(2011, 6, 21),
                    Tags = new() { "Video", "Editing", "Professional", "Apple" },
                },
                new App
                {
                    Id = Guid.Parse("99862caf-93c4-41a4-9055-7a1af9c9726e"),
                    ShortName = "Logic Pro",
                    FullName = "Logic Pro",
                    Description =
                        "Logic Pro предназначен для записи, редактирования и сведения музыки в профессиональной студии на Mac.",
                    DescriptionEn =
                        "Logic Pro is a music production app for recording, editing, and mixing audio on Mac.",
                    Developer = "Apple",
                    Category = "Media",
                    Price = 199.99m,
                    Version = "11.0",
                    SizeMB = 1200,
                    Country = "US",
                    AgeRating = "4+",
                    Color = "#FF6B00",
                    IsFeatured = false,
                    IsInStock = true,
                    DownloadCount = 1800000,
                    ReleaseDate = Utc(1993, 1, 1),
                    Tags = new() { "Music", "Audio", "Production", "Apple" },
                },
                new App
                {
                    Id = Guid.Parse("81bf2563-391e-4b32-8955-863f98b20d65"),
                    ShortName = "Steam",
                    FullName = "Steam – Game Launcher",
                    Description = "Steam позволяет покупать, загружать и запускать видеоигры, а также общаться с игровым сообществом.",
                    DescriptionEn =
                        "Steam is a platform for purchasing, downloading, and playing PC games.",
                    Developer = "Valve Corporation",
                    Category = "Games",
                    Price = 0,
                    Version = "3.0",
                    SizeMB = 347.2,
                    Country = "US",
                    AgeRating = "17+",
                    Color = "#1B2838",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 30000000,
                    ReleaseDate = Utc(2003, 9, 12),
                    Tags = new() { "Games", "Gaming", "Valve", "Store" },
                },
                new App
                {
                    Id = Guid.Parse("7f98ddcd-e009-4aaf-9354-94e5b7c7e0e9"),
                    ShortName = "Spotify",
                    FullName = "Spotify – Music & Podcasts",
                    Description = "Spotify предоставляет доступ к музыкальным композициям, подкастам и аудиокнигам.",
                    DescriptionEn =
                        "Spotify offers music, podcasts, and audiobooks for streaming.",
                    Developer = "Spotify AB",
                    Category = "Media",
                    Price = 0,
                    Version = "1.2.32",
                    SizeMB = 231.5,
                    Country = "SE",
                    AgeRating = "4+",
                    Color = "#1DB954",
                    IsFeatured = true,
                    IsInStock = true,
                    DownloadCount = 50000000,
                    ReleaseDate = Utc(2008, 10, 7),
                    Tags = new() { "Music", "Podcasts", "Streaming", "Audio" },
                },
                new App
                {
                    Id = Guid.Parse("79f5b512-9182-43dd-93f5-c75553983367"),
                    ShortName = "Telegram",
                    FullName = "Telegram Messenger",
                    Description =
                        "Telegram позволяет обмениваться сообщениями и файлами на телефонах и компьютерах, уделяя внимание безопасности.",
                    DescriptionEn =
                        "Telegram is a cloud messaging app for sharing messages and files across devices.",
                    Developer = "Telegram FZ-LLC",
                    Category = "Social",
                    Price = 0,
                    Version = "10.9.2",
                    SizeMB = 98.4,
                    Country = "AE",
                    AgeRating = "4+",
                    Color = "#2AABEE",
                    IsFeatured = false,
                    IsInStock = true,
                    DownloadCount = 40000000,
                    ReleaseDate = Utc(2013, 8, 14),
                    Tags = new() { "Messaging", "Privacy", "Social", "Chat" },
                },
                CreateSeedApp("5fad72e5-4103-45e6-8238-b06d01e491e6", "Sublime Text", "Sublime Text", "Sublime HQ", "Development",
                    "Sublime Text представляет собой быстрый редактор кода и текста с подсветкой синтаксиса, множественным выделением и удобной навигацией по проекту.", "Sublime Text is a fast text and code editor with syntax highlighting, multiple selections, and efficient project navigation.", 54.99m, "#FF9800"),
                CreateSeedApp("355a33d8-7e3a-4d4d-b8a9-6da1d223dfbb", "GitHub Desktop", "GitHub Desktop", "GitHub", "Development",
                    "GitHub Desktop упрощает работу с репозиториями Git: просматривайте изменения, создавайте ветки, коммиты и синхронизируйте проекты без командной строки.", "GitHub Desktop simplifies working with Git repositories. Review changes, create branches and commits, and sync projects without using the command line.", 0m, "#24292F"),
                CreateSeedApp("70c8a452-9b5d-46e5-b235-26919426a197", "Trello", "Trello", "Atlassian", "Productivity",
                    "Trello помогает планировать проекты и повседневные задачи с помощью наглядных досок, списков и карточек. Удобно отслеживать прогресс команды и сроки.", "Trello helps organize projects and daily tasks using visual boards, lists, and cards. Track team progress and deadlines in one place.", 0m, "#0079BF"),
                CreateSeedApp("9b2d6bf6-bd3d-4d65-9104-d7fff16048ca", "Signal", "Signal Messenger", "Signal Foundation", "Social",
                    "Signal предназначен для защищённого обмена сообщениями, голосовых и видеозвонков. Поддерживает личное общение и групповые чаты с шифрованием.", "Signal provides private messaging, voice calls, and video calls. It supports encrypted personal conversations and group chats.", 0m, "#3A76F0"),
                CreateSeedApp("adf12bb9-0b70-482e-bb35-d9e7655e0c7d", "WhatsApp", "WhatsApp", "Meta", "Social",
                    "WhatsApp позволяет общаться в личных и групповых чатах, обмениваться фотографиями и документами, совершать голосовые и видеозвонки.", "WhatsApp brings personal and group messaging, photo and document sharing, and voice and video calls together.", 0m, "#25D366"),
                CreateSeedApp("ab4198af-470d-49a1-ab61-0570931233b6", "7-Zip", "7-Zip File Archiver", "Igor Pavlov", "Utilities",
                    "7-Zip представляет собой утилиту для создания и распаковки архивов. Поддерживает различные форматы, помогает уменьшать размер файлов и защищать архивы паролем.", "7-Zip creates and extracts archives in a variety of formats. Compress files to save space and protect archives with a password.", 0m, "#C0392B"),
                CreateSeedApp("8a4fcc2f-bd0b-49be-9462-509bada17cf9", "PowerToys", "Microsoft PowerToys", "Microsoft", "Utilities",
                    "Microsoft PowerToys расширяет возможности Windows, помогая организовать окна, быстро находить команды и выполнять повседневные операции с файлами.", "Microsoft PowerToys extends Windows with productivity utilities for organizing windows, finding commands, and performing everyday file operations.", 0m, "#2B579A"),
                CreateSeedApp("5e5af76e-166a-4bbb-9236-26e65cb61ecd", "Anki", "Anki Flashcards", "Anki", "Education",
                    "Anki помогает запоминать материал с помощью карточек и интервального повторения. Подходит для изучения языков, подготовки к экзаменам и освоения терминов.", "Anki helps you remember material using flashcards and spaced repetition. It is useful for learning languages, preparing for exams, and mastering terminology.", 0m, "#1679C5"),
                CreateSeedApp("0a1c4e9f-467a-4857-b400-58a0ffcaed59", "Duolingo", "Duolingo", "Duolingo", "Education",
                    "Duolingo предлагает короткие интерактивные упражнения для изучения иностранных языков. Занятия помогают тренировать чтение, письмо и восприятие речи.", "Duolingo offers short interactive language lessons that help you practice reading, writing, and listening comprehension.", 0m, "#58CC02"),
                CreateSeedApp("f9d3e836-1b5c-4e81-932d-823293a3a6b7", "GnuCash", "GnuCash", "GnuCash Project", "Finance",
                    "GnuCash помогает вести личный и небольшой бизнес-учёт: регистрировать доходы и расходы, управлять счетами и формировать финансовые отчёты.", "GnuCash helps manage personal and small-business accounting, record income and expenses, manage accounts, and generate financial reports.", 0m, "#0E8A60"),
                CreateSeedApp("c735aeb4-b403-4f5e-9ec3-482cbfafc098", "TradingView", "TradingView", "TradingView", "Finance",
                    "TradingView предоставляет интерактивные графики финансовых рынков, инструменты технического анализа и списки наблюдения за интересующими инструментами.", "TradingView provides interactive financial market charts, technical analysis tools, and watchlists for following instruments of interest.", 14.99m, "#2962FF"),
                CreateSeedApp("f3a3a426-73ee-437c-a8df-f552d9ee98d7", "Money Manager", "Money Manager", "Realbyte", "Finance",
                    "Money Manager помогает учитывать ежедневные расходы и доходы, распределять операции по категориям, контролировать бюджет и анализировать динамику финансов.", "Money Manager helps track everyday income and expenses, categorize transactions, manage a budget, and analyze financial trends.", 4.99m, "#ED8B00"),
                CreateSeedApp("06dc04a9-fb57-4915-af8e-8ddfc2e0969c", "Fitbit", "Fitbit", "Google", "Health",
                    "Fitbit помогает следить за физической активностью, тренировками и показателями сна. Наглядные сводки помогают формировать полезные ежедневные привычки.", "Fitbit helps track physical activity, workouts, and sleep metrics. Clear summaries support building healthier daily habits.", 0m, "#00B0B9"),
            };

        private static App CreateSeedApp(string id, string shortName, string fullName,
            string developer, string category, string description, string descriptionEn,
            decimal price, string color) => new()
            {
                Id = Guid.Parse(id),
                ShortName = shortName,
                FullName = fullName,
                Developer = developer,
                Category = category,
                Description = description,
                DescriptionEn = descriptionEn,
                Price = price,
                Version = "1.0",
                Country = "US",
                AgeRating = "4+",
                Color = color,
                ReleaseDate = Utc(2024, 1, 1),
                IsInStock = true
            };

        // ── Seed — Users ─────────────────────────────────────────────────────────

        protected static List<User> SeedUsers() =>
            new()
            {
                new User
                {
                    Id = Guid.Parse("4fb0e47a-3971-43db-9716-5df42e41e66a"),
                    Login = "admin",
                    PasswordHash = HashPassword("admin"),
                    FirstName = "Admin",
                    LastName = "User",
                    Email = "admin@appstore.local",
                    Role = UserRole.Admin,
                    Balance = User.StartingBalance,
                    AvatarColor = "#FF3B30",
                },
                new User
                {
                    Id = Guid.Parse("414603a5-19f8-4920-8d61-1fb8384acfb6"),
                    Login = "user",
                    PasswordHash = HashPassword("1234"),
                    FirstName = "Regular",
                    LastName = "User",
                    Email = "user@appstore.local",
                    Role = UserRole.User,
                    Balance = User.StartingBalance,
                    AvatarColor = "#34C759",
                },
            };

        // ── Seed — UsersApps ─────────────────────────────────────────────────────────

        protected static List<UsersApps> SeedUsersApps() => new();
    }
}
