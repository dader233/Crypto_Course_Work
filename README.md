# Messenger

Учебный проект: мессенджер с собственной реализацией криптографии.

## Запуск

Требуются .NET SDK 10 и Docker Desktop.

```powershell
docker compose -f deploy/compose.yaml up -d
```

Откройте `Messenger.sln` в Rider и запустите:

1. `Messenger.Server`.
2. Два экземпляра `Messenger.Client`.

Сервер: `http://localhost:5080`.
