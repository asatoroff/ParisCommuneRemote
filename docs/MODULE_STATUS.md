# Статус модулей

| Модуль | Статус | Примечание |
|---|---|---|
| Удалённый рабочий стол LAN | Прототип | Требует проверки потока кадров и ввода на Windows |
| Сканер LAN | Прототип | Ограничивать диапазон и частоту запросов |
| Сообщения LAN | Прототип | Нужны hardening и аудит |
| Серверы/WinRM/SMB | План/частичный прототип | Проверить права и рабочую группу |
| Резервное копирование | MVP-эскиз | Проверить целостность, ACL, восстановление и retention |
| RAID/SMART | Частичный фундамент | Универсальный сбор аппаратного RAID не гарантируется |
| Мониторинг UPS | Запланирован | SNMP/вендорские адаптеры |
| Карта сети | Запланирована | Нужна достоверная топология |
| Центр безопасности | Запланирован | Только безопасные проверки, без отключения защит |
| Паспорт сервера | Модели добавлены | Сбор инвентаризации впереди |
| Управление ПО/обновлениями | Запланировано | Dry-run, подпись пакетов, окно обслуживания |
| Автоматизация | Модели добавлены | Исполнитель и подтверждения впереди |
| Алекс | Запланирован | Анализ только подтверждённых данных; действия с подтверждением |

## Текущий инкремент — паспорт сервера
- [x] Локальная инвентаризация Windows и томов.
- [x] Отображение паспорта в отдельной вкладке WPF.
- [ ] Удалённый сбор по WinRM/агенту.
- [ ] Физическая память, модели/серийные номера дисков и SMART.
- [ ] Экспорт паспорта в JSON/CSV и история изменений.

## Android Admin — первая итерация

**Сделано:** создан отдельный `mobile-admin/` проект Kotlin/Jetpack Compose; тёмный русский UI; обзор, устройства, события, настройки; локальное добавление устройств; карточка сервера с точками входа в паспорт, метрики, backup, удалённый экран и перезагрузку; определён интерфейс `AdminRepository`.

**Не сделано:** реальная сеть и pairing; LAN TLS; Relay routing; авторизация; сохранение каталога; метрики/инвентаризация с Host; backup и удалённые команды; RDP/стриминг; push. Интерфейс показывает эти действия как недоступные, не имитируя успешное выполнение.

**Безопасность:** Android manifest запрещает cleartext traffic, не запрашивает опасные разрешения и не хранит секреты. Перед подключением реальных команд необходимы Android Keystore, pinning/mTLS, pairing с подтверждением на Host, минимальные capabilities и аудит.


## Android admin — pairing foundation (v0.2)
- Added shared pairing ticket/approval contracts and validation rules.
- Android can import a short-lived JSON pairing ticket, validate expiry/TLS endpoint/certificate fingerprint and save endpoint metadata encrypted with Android Keystore AES-GCM.
- Imported devices remain pending; no remote command is enabled.
- QR scanning, Host-side approval/nonce consumption, pinned TLS transport and Relay integration remain TODO.

## Mobile central-controller API — development MVP

- Added HTTPS-only ASP.NET Core Mobile Control API hosted by the Windows Host process.
- Android settings screen can call the central controller overview endpoint; it does not connect directly to managed PCs.
- Added authenticated device heartbeat ingestion, central device overview/list, and allowlisted command queue/poll endpoints.
- API requires a configured PFX and 32+ character bearer token; no HTTP fallback.
- Not production complete: shared bearer token, in-memory registry/queue, no agent polling integration, no command execution/result channel, no QR pairing issuance/approval, no Relay routing, no desktop streaming. Full Windows/Android builds not run in this environment.

## Roadmap expansion — approved modules

Утверждены 12 направлений: Алекс, удалённый рабочий стол, ПО/обновления, backup/restore, безопасность, автоматизация, RAID/SMART/UPS, пользователи/права, инвентаризация/лицензии, Telegram/Android уведомления, карта сети/помещений, веб-панель. Подробные приоритеты и зависимости — `ROADMAP_TECHNICAL_2026-12.md`.

### P0 controller diagnostics/audit increment
- [x] API событий диагностики `/api/v1/mobile/events`.
- [x] API аудита `/api/v1/mobile/audit`.
- [x] Первичные пороговые события CPU/RAM/disk free.
- [x] Запись аудита API в JSONL под CommonApplicationData.
- [x] Command status и endpoint приёма результата Agent.
- [x] Android API-клиент чтения событий и аудита.
- [ ] Agent ещё не интегрирован с новым result endpoint; требуется реализация и тестирование.
- [ ] События и команды пока не имеют полной персистентности; очередь/реестр устройств в памяти.
- [ ] Общий bearer token заменить на индивидуальные ключи, pairing, mTLS/RBAC и отзыв доверия.
- [ ] Не считать диагностические пороги полноценным ИИ-диагностом Алекс.

## Алекс — чат MVP
- Android: отдельная вкладка «Алекс», текстовый чат.
- Автономно: встроенные правила отвечают по дискам, CPU, RAM, резервным копиям, сети и общим ошибкам.
- Не требуется голос, облако или интернет.
- Ограничение: пока нет связи с реальной телеметрией/историей серверов; ответы не исполняют команды и не являются полноценной LLM.
- Следом: центральный диагностический API, SQLite-контекст, доказательства и подтверждаемое исправление.
