# Настройка AppStore

## Подключение клиента

В [Settings.cs](../AppStore.Core/Configuration/Settings.cs) значения загружаются в таком порядке: встроенные настройки, `appsettings.json`, `.env`, переменные процесса. Непустое значение следующего слоя заменяет предыдущее для поддерживаемых ключей. Изменения требуют перезапуска клиента.

Для каждого файла используется первое совпадение: каталог сборки, текущий рабочий каталог, затем каталог на три уровня выше сборки. Если изменение файла в корне не сработало, проверьте, какую копию использует запущенная сборка. Не публикуйте локальные параметры доступа.

| Ключ | Где применяется |
|---|---|
| `DB_HOST`, `DB_PORT_FROM` | Адрес PostgreSQL со стороны WPF. Для локального Compose: `localhost`, `5433`. |
| `DB_NAME` | База клиента. В Compose по умолчанию `appstore`. |
| `DB_ADMIN`, `DB_ADMIN_PASS` | Пользователь и пароль базы. Это не учётная запись магазина. |
| `DB_PORT_TO`, `DB_VOLUME` | Внутренний порт и том контейнера. Используются в [docker-compose.yml](../docker-compose.yml). |
| `APP_ENV`, `DEFAULT_LANGUAGE`, `DEFAULT_THEME` | Свойства `Settings`. При входе интерфейс применяет язык и тему из профиля пользователя. |
| `APPSTORE_STORAGE_ROOT` | Каталог пакетов и установок. Читается напрямую из переменной процесса в [CompositionRoot](../Configuration/CompositionRoot.cs). Одна запись в `.env` его не переключит. |

Compose запускает `postgres:16-alpine`. Файл `.env` для Compose и настройки уже созданной базы могут отличаться: для существующего тома используйте действующую роль. Перед первым входом проверьте `docker compose ps`. Состояние `healthy` подтверждает доступность сервера, но не права клиента на выбранную базу.

## Отдельная демонстрация

Для проверки используйте отдельную базу и отдельный каталог. Подготовьте пустую БД `appstore_demo_local` на своём сервере и настройте учётные данные локально. В новом окне PowerShell из корня проекта:

```powershell
$env:DB_HOST = 'localhost'
$env:DB_PORT_FROM = '5433'
$env:DB_NAME = 'appstore_demo_local'
$env:APPSTORE_STORAGE_ROOT = Join-Path $env:LOCALAPPDATA 'AppStore-Demo'
dotnet run --project Project.csproj
```

Без переопределения файлы попадают в `%LOCALAPPDATA%\AppStore`. Новая база при старом каталоге не изолирует программы: у начальных карточек идентификаторы повторяются. Для резервной копии нужны [база и соответствующие файлы](DATABASE.md).

## Интеграционные тесты

Тесты создают и меняют записи, восстанавливают каталог и удаляют временные схемы. Не используйте основной экземпляр магазина. Не запускайте несколько наборов одновременно на одном стенде.

- **EF Core:** `appstore_test`. Фикстура проверяет имя до подключения. Нужны права на создание схем и, если тестовой базы ещё нет, на создание базы.
- **ADO.NET:** `appstore_test_ado`. Для прямых проверок ADO фикстура формирует отдельный `.env` в выходном каталоге тестов с тем же адресом, портом и тестовой ролью, что и EF Core. Пароль тестовой роли обязателен в переменной окружения `DB_ADMIN_PASS`; в тестовом коде он не хранится. Используйте изолированный сервер, совместимый с [фикстурой](../tests/integration/AppStore.IntegrationTests/DatabaseIntegrationTests.cs).

В отдельном окне PowerShell задайте параметры тестовой роли и выполните:

```powershell
$env:DB_HOST = 'localhost'
$env:DB_PORT_FROM = '5433'
$env:DB_NAME = 'appstore_test'
$env:DB_ADMIN = 'postgres' # тестовая роль
$env:DB_ADMIN_PASS = [System.Net.NetworkCredential]::new('', (Read-Host 'Пароль тестовой роли' -AsSecureString)).Password
dotnet build Project.sln
dotnet test Project.sln --no-build
```

Чтобы прогнать только БД, замените последнюю команду на `dotnet test tests/integration/AppStore.IntegrationTests/AppStore.IntegrationTests.csproj --no-build`. После проверки закройте тестовое окно PowerShell, чтобы не запустить из него клиент с `DB_NAME=appstore_test`.

[Запуск](../README.md) · [Приёмка](project/PLAN.md)
