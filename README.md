# PasswordApi

Сервис ссылок с ограниченным сроком и числом просмотров для IIS и ASP.NET. Версия 1.3.0.

## Обновление действующего сайта

Сохраните рабочие Web.config и App_Data. Скопируйте из архива IIS файлы Api.ashx, View.ashx и App_Code. В appSettings существующего Web.config добавьте или измените один параметр:

```xml
<add key="MaxViews" value="3"/>
```

Это лимит по умолчанию и верхняя граница. При отсутствии параметра используется один просмотр. Параметр maxViews в POST может уменьшить лимит. Ответ содержит фактические maxViews и expiresMinutes. У существующих ссылок сохраняется прежний лимит. Каждое открытие, обновление страницы или автоматическая загрузка ссылки почтовым сканером может израсходовать просмотр.

В архиве для IIS файл Web.config.example предназначен для новой установки. Переименуйте его в Web.config только при создании сайта и задайте свои настройки по [инструкции](docs/INSTALL.md).

## Возможности

- 🔐 Шифрование секретов на диске (AES-256-CBC, случайный IV)
- 🔗 Одноразовые ссылки с GUID
- ⏱ TTL ссылки (по умолчанию 1440 мин, максимум 10080)
- Удаление файла после последнего разрешённого просмотра
- 🧹 Ленивая очистка просроченных файлов
- 🔑 Авторизация по API-ключу + фильтр по IP
- 🎨 Страница просмотра в фирменном стиле
- 📱 Адаптивная вёрстка
- 🌐 UTF-8 по всему стеку

## Документация

| Документ | Описание |
|---|---|
| [Установка](docs/INSTALL.md) | Развёртывание на IIS, права, ключи, проверка |
| [API](docs/API.md) | Эндпоинты, параметры, коды ответов |
| [Примеры вызова](docs/EXAMPLES.md) | C#, PowerShell, curl, Python |
| [Конфигурация](docs/CONFIGURATION.md) | Все параметры `Web.config` |
| [Безопасность](docs/SECURITY.md) | Угрозы, меры защиты, чек-лист |

## Структура проекта

```
passwordApi/
├── App_Code/
│   ├── SecretStore.cs        # Шифрование, хранение, атомарное извлечение
│   └── ApiAuth.cs            # Проверка X-Api-Key и IP
├── App_Data/
│   └── secrets/              # Зашифрованные файлы (не в git)
│       └── web.config        # deny all
├── Api.ashx                  # POST /Api.ashx — создать ссылку
├── View.ashx                 # GET  /View.ashx?id=... — просмотр пароля
└── Web.config
```

## Требования

- Windows Server 2016+ / Windows 10+
- IIS 10+ с ролями ASP.NET 4.8, Static Content, Request Filtering
- .NET Framework 4.7.2+

## Быстрый старт

```powershell
# 1. Сгенерировать два разных ключа
[Convert]::ToBase64String((1..32 | %{Get-Random -Max 256}))   # EncryptionKey
[Convert]::ToBase64String((1..48 | %{Get-Random -Max 256}))   # ApiKey

# 2. Заполнить Web.config (см. docs/CONFIGURATION.md)

# 3. Дать права пулу приложений
icacls "C:\inetpub\wwwroot\passwordApi\App_Data\secrets" `
  /grant "IIS AppPool\passwordApi:(OI)(CI)M"

# 4. Проверить
curl.exe -X POST https://your-domain.example/Api.ashx `
  -H "X-Api-Key: ВАШ_КЛЮЧ" `
  -H "Content-Type: application/json" `
  -d "{\"secret\":\"test\",\"ttl\":5}"
```

Подробнее — в [docs/INSTALL.md](docs/INSTALL.md).

## Как это работает

1. Клиент POST-ит `secret` на `Api.ashx`.
2. `SecretStore.Create` шифрует и атомарно пишет `App_Data\secrets\{guid}.secret`.
3. API возвращает `View.ashx?id={guid}`.
4. Получатель открывает URL.
5. `SecretStore.Take` блокирует файл и сохраняет счётчик до возврата ответа.
6. Когда лимит исчерпан или время истекло, сервер возвращает 404.

## Лицензия

MIT (или укажите свою).
