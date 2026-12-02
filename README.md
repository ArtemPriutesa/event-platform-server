# Event Platform

Мікросервісна платформа для організаторів подій і відвідувачів. Event Catalog керує подіями, Ticketing — квитками й бронюваннями, Reviews — відгуками, Auth та IdentityServer — ідентифікацією. Payments надає демонстраційний API; Notifications і Discussions описані як цільові контексти, але їх API ще не реалізовані.

## Зміст

- [Архітектура та дані](#архітектура-та-дані)
- [Швидкий запуск](#швидкий-запуск)
- [Ініціалізація баз даних](#ініціалізація-баз-даних)
- [Перевірка стану та тести](#перевірка-стану-та-тести)
- [Event Catalog API](#event-catalog-api)
- [Ticketing API](#ticketing-api)
- [Reviews API](#reviews-api)
- [Конфігурація та відновлення](#конфігурація-та-відновлення)
- [Структура репозиторію та ERD](#структура-репозиторію-та-erd)

## Архітектура та дані

| Сервіс / контекст | Агрегати | База даних та реалізація |
|---|---|---|
| Event Catalog | `Organizer`, `Category`, `Event` із `EventVenue` та `EventTag` | PostgreSQL; Domain, BLL, DAL, API; DAL використовує ADO.NET/Dapper, спільну сесію й Unit of Work |
| Ticketing | `TicketType`, `Reservation` із `ReservationDetails` і `ReservationItems`, `Ticket` | PostgreSQL; тришаровий ASP.NET Core та EF Core Code First |
| Reviews | `Review` із вкладеними автором, коментарями й фото | MongoDB; Api, Application, Domain, Infrastructure, MediatR |
| Payments | `Payment` | Demo ASP.NET Core API; endpoints захищені permission scopes; власного сховища ще немає |
| Auth / Identity | `ApplicationUser`, ролі та refresh-токени | ASP.NET Identity у SQL Server, окремі Auth API та Duende IdentityServer з EF configuration і grants stores |
| Інші цільові контексти | `Notification`, `Discussion` | Описані в моделі предметної області; окремі API ще не реалізовані |

Кожна база має одного власника даних. Спільних таблиць і SQL foreign keys між базами немає. UUID `PublicId` є міжсервісним ідентифікатором, а не зовнішнім ключем БД. Для інтеграційних подій потрібні ідемпотентні обробники; transactional outbox рекомендований для надійної доставки, але брокер повідомлень у рішенні не налаштований.

### Правила копіювання даних

| Дані | Джерело істини та копії | Правило |
|---|---|---|
| `Event.PublicId` | Event Catalog; посилання в Ticketing і Reviews | UUID незмінний; використовується без FK між базами. |
| Назва події | Event Catalog; знімок у `TicketType.EventTitleSnapshot`, бронюванні й відгуку | Назву в типі квитка можна оновлювати після інтеграційної події; історичні знімки не переписуються. |
| `TicketType.Name`, `TicketType.Price` | Ticketing; знімки в `ReservationItems` | Фіксуються під час бронювання й не змінюються після редагування типу квитка. |
| `Reservation.PublicId` і сума | Ticketing; запланована копія в Payments | Платіж зберігає знімок суми підтвердженого бронювання; статус платежу не є джерелом статусу бронювання. Payments API ще немає. |
| `Ticket.PublicId` | Ticketing; посилання у Reviews | Reviews зберігає UUID. Перевірка квитка через Ticketing потребує інтеграції. |
| `UserPublicId`, `author.displayName` | Зовнішній сервіс профілів; посилання/знімок у Ticketing і Reviews | Ім’я автора в опублікованому відгуку зберігається як історичний знімок. |
| Назва події у сповіщенні | Event Catalog; майбутній знімок у Notifications | Зберігати назву на момент надсилання; Notifications API ще немає. |

SQL-таблиці використовують локальні `BIGINT GENERATED ALWAYS AS IDENTITY` ключі та UUID для міжсервісного обміну. У SQL-сутностях також є поля аудиту, м’якого видалення й `version`; умовне оновлення має перевіряти очікувану версію та кількість змінених рядків. MongoDB використовує ObjectId для `_id` відгуку й UUID-рядки як зовнішні посилання.

## Швидкий запуск

Потрібні .NET SDK 10 і Docker Desktop із запущеним Docker Engine. Перед першим запуском згенеруйте паролі та збережіть їх у user secrets AppHost (виконати один раз):

```powershell
$postgresPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$mongoPassword = [Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
# SQL Server вимагає великі й малі літери, цифри та символи; hex-пароль цю вимогу не виконує.
$sqlPassword = 'Aa7!' + [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$jwtSecret = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(48))
$keycloakAdminPassword = [Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
dotnet user-secrets set Parameters:postgres-password $postgresPassword --project Platform.AppHost\Platform.AppHost.csproj
dotnet user-secrets set Parameters:mongo-password $mongoPassword --project Platform.AppHost\Platform.AppHost.csproj
dotnet user-secrets set Parameters:sql-password $sqlPassword --project Platform.AppHost\Platform.AppHost.csproj
dotnet user-secrets set Parameters:jwt-secret $jwtSecret --project Platform.AppHost\Platform.AppHost.csproj
dotnet user-secrets set Parameters:keycloak-admin-password $keycloakAdminPassword --project Platform.AppHost\Platform.AppHost.csproj
Remove-Variable postgresPassword, mongoPassword, sqlPassword, jwtSecret, keycloakAdminPassword
```

Потім із кореня репозиторію запустіть:

```powershell
dotnet run --project Platform.AppHost\Platform.AppHost.csproj --launch-profile http
```

Aspire AppHost створює PostgreSQL, MongoDB, Redis і SQL Server з постійними volumes; SQL Server містить окремі `IdentityDb`, `IdentityServerConfigurationDb` і `IdentityServerGrantsDb`. Keycloak у Aspire використовує базу `keycloak` у PostgreSQL; Pulumi створює realm, scopes, clients, ролі та demo-користувачів. IdentityServer доступний через Gateway за шляхом `/identity`. Паролі ресурсів та HMAC-ключ Auth.Api зберігаються в user secrets AppHost. IdentityServer автоматично застосовує міграції спільної бази `IdentityDb` та власних Configuration і Persisted Grant stores, а також засіває OIDC-конфігурацію під час запуску. У Development IdentityServer підписує власні токени developer-сертифікатом; поза Development обов'язкові `IdentityServer:SigningCertificate:Path` і пароль PFX у `IdentityServer:SigningCertificate:Password`. Для Event Catalog треба окремо застосувати SQL-скрипти з розділу [ініціалізації баз](#ініціалізація-баз-даних). URL API, журнали та фактичні порти доступні в Aspire Dashboard.

## Ініціалізація баз даних

### Event Catalog: перше створення схеми

Після запуску AppHost візьміть порт і параметри PostgreSQL з Aspire Dashboard. З кореня репозиторію виконайте:

```powershell
$connection = "Host=localhost;Port=<порт>;Database=event_catalog;Username=<користувач>;Password=<пароль>"
psql $connection -v ON_ERROR_STOP=1 -f db\p1\schema.sql
psql $connection -v ON_ERROR_STOP=1 -f db\p1\procedures.sql
psql $connection -v ON_ERROR_STOP=1 -f db\p1\seed.sql
```

`schema.sql` не призначений для повторного застосування. `db\p1\verify.sql` містить необов’язкову перевірку переходу статусу події. Для PostgreSQL, запущеного окремо від Aspire, можна створити базу через `createdb event_catalog` і використовувати `psql -d event_catalog`.

### Ticketing

AppHost створює базу `ticketing`, а Ticketing API застосовує EF Core міграції при старті. Не застосовуйте `db\p2\schema.sql` до цієї бази перед міграціями. `db\p2\seed.sql` — приклад окремого seed для самостійно створеної бази. У Development після міграцій додається ідемпотентний демонстраційний тип квитка.

### MongoDB / Reviews

Під час запуску Reviews створює індекси й додає два демонстраційні відгуки, лише якщо колекція порожня. Для окремої ручної ініціалізації з кореня репозиторію:

```powershell
mongosh "mongodb://localhost:27017/event_platform_payments" --file db\p3\collections.js
mongosh "mongodb://localhost:27017/event_platform_payments" --file db\p3\seed.js
```

Seed-скрипти MongoDB можна запускати повторно. Приклади документів наведені в `db\p3\examples.json`.

## Перевірка стану та тести

Знайдіть URL API в Aspire Dashboard і викличте `GET /health`. Успішна відповідь має `status: healthy` і `database: connected`.

| Endpoint | Перевірка |
|---|---|
| Event Catalog `GET /health` | PostgreSQL-з’єднання та запит `SELECT 1` |
| Ticketing `GET /health` | Доступність PostgreSQL через EF Core |
| Reviews `GET /health` | MongoDB-команда `ping` |

Swagger кожного API доступний за `/swagger` у середовищі Development.

Для локальної автоматизованої перевірки:

```powershell
dotnet build Platform.sln
dotnet test Platform.sln
```

У рішенні є тестовий проєкт `Services\Ticketing\Ticketing.Tests`. Перевірка API з базами потребує запущених контейнерів і підготовленої схеми Event Catalog.

## Event Catalog API

Сервіс керує подіями, категоріями, організаторами й тегами. Ідентифікатор `{id}` у маршрутах — локальний числовий ID сервісу; між сервісами використовується `PublicId`.

| Метод і шлях | Призначення |
|---|---|
| `GET /api/events?search=&status=&categoryId=` | Пошук і фільтрація подій |
| `GET /api/events/{id}` | Деталі події, місце проведення та теги |
| `POST /api/events` | Створити чернетку разом із місцем проведення |
| `PUT /api/events/{id}` | Оновити чернетку |
| `POST /api/events/{id}/publish` | Опублікувати подію |
| `POST /api/events/{id}/finish` | Завершити подію |
| `POST /api/events/{id}/cancel` | Скасувати подію |
| `DELETE /api/events/{id}` | М’яко видалити подію |
| `PUT` / `DELETE /api/events/{id}/tags/{tagId}` | Додати або прибрати тег |
| `GET /api/categories`, `/api/organizers`, `/api/tags` | Отримати довідники |

Дозволені переходи статусу перевіряються сервісом. SQL-схема, процедури та seed розміщені в `db\p1`.

Приклад тіла `POST /api/events`:

```json
{
  "organizerId": 1,
  "categoryId": 1,
  "title": "Demo event",
  "description": "Event description",
  "startsAt": "2099-06-15T18:00:00+03:00",
  "endsAt": "2099-06-15T21:00:00+03:00",
  "venue": {
    "name": "Central Hall",
    "address": "1 Main Street",
    "city": "Kyiv",
    "country": "Ukraine",
    "capacity": 500
  }
}
```

## Ticketing API

Ticketing керує типами квитків, бронюваннями й виданими квитками. Бронювання утримує кількість квитків у транзакції на 15 хвилин; підтвердження випускає квитки, скасування звільняє резерв.

| Метод і шлях | Призначення |
|---|---|
| `GET /api/ticket-types?page=1&pageSize=10&search=standard&sortBy=price&sortDir=asc` | Фільтрація та пагінація типів |
| `GET /api/ticket-types/{id}` | Отримати тип квитка |
| `POST /api/ticket-types` | Створити тип квитка |
| `PUT /api/ticket-types/{id}/price` | Змінити ціну |
| `POST /api/reservations` | Створити бронювання |
| `GET /api/reservations/{id}` | Отримати бронювання з eager loading |
| `GET /api/reservations/{id}/explicit` | Отримати бронювання з explicit loading |
| `GET /api/reservations/{id}/ticket-types` | LINQ-запит через `reservation_items` |
| `POST /api/reservations/{id}/confirm` | Підтвердити бронювання та випустити квитки |
| `POST /api/reservations/{id}/cancel` | Скасувати бронювання й звільнити резерв |
| `POST /api/tickets/{publicId}/use` | Позначити квиток використаним |

POST-запити створення повертають `201 Created`; помилка валідації — `400`, відсутній ресурс — `404`, конфлікт статусу чи залишку — `409`. Для створення ідемпотентного SQL-скрипту міграцій:

```powershell
dotnet ef migrations script --idempotent --project Services\Ticketing\Ticketing.Dal --startup-project Services\Ticketing\Ticketing.Api --output db\p2\migrations.sql
```

## Reviews API

Reviews використовує Clean Architecture: контролери передають команди й запити через MediatR, а Infrastructure працює з MongoDB. Відгук зберігає автора, фото й коментарі як вкладені дані.

| Метод і шлях | Призначення |
|---|---|
| `GET /api/reviews?eventPublicId=&search=&page=1&pageSize=20` | Список і пошук відгуків |
| `GET /api/reviews/{id}` | Отримати відгук за Mongo ObjectId |
| `POST /api/reviews` | Створити відгук |
| `PUT /api/reviews/{id}` | Оновити відгук із перевіркою `expectedVersion` у тілі |
| `DELETE /api/reviews/{id}?expectedVersion=1` | Видалити відгук із перевіркою версії |

Створення приймає `eventPublicId`, `eventTitleSnapshot`, `ticketPublicId`, `userPublicId`, `displayName`, необов’язкові `avatarUrl`/`authorEmail`, `rating` від 1 до 5, `text` і `photos`. Один користувач може залишити не більше одного відгуку на подію; квиток не може бути використаний для кількох відгуків. Перевірка квитка через Ticketing потребує міжсервісної інтеграції. Конфлікт конкурентної зміни повертає `409`; валідація — `400`, відсутність — `404`.

Для пошуку створюються індекси за подією/датою й текстом та унікальні індекси за парою подія-користувач і за квитком. Для AutoMapper 16 задайте ліцензійний ключ через `AutoMapper:LicenseKey` або `AUTOMAPPER_LICENSE_KEY`.

## Конфігурація та відновлення

- Не застосовуйте `db\p1\schema.sql` повторно до вже створеної схеми.
- Не застосовуйте `db\p2\schema.sql` перед EF Core міграціями.
- Для окремого запуску Event Catalog задайте `ConnectionStrings:EventCatalog`, Ticketing — `ConnectionStrings:Ticketing`, Reviews — `MongoDb:ConnectionString` і `MongoDb:DatabaseName`.
- Якщо PostgreSQL або MongoDB зі старого volume відхиляє пароль AppHost, використовуйте окремий названий volume для нової лабораторної або синхронізуйте пароль бази з параметром. Не видаляйте старі volumes: у них можуть бути потрібні дані.

## Структура репозиторію та ERD

- `Platform.AppHost` — Aspire AppHost.
- `Services\EventCatalog`, `Services\Ticketing`, `Services\Reviews` — сервіси.
- `Services\<Service>\<Service>.Api\Protos` — gRPC контракти серверів; `Platform.Aggregator\Protos` — клієнтські контракти.
- `Platform.ServiceDefaults\Caching` — спільний L1/L2 cache-aside та метрики кешу.
- `db\p1`, `db\p2`, `db\p3` — SQL/JavaScript схеми, seed і приклади документів.
- `docs\event-service-erd.drawio`, `docs\ticketing-service-erd.drawio`, `docs\payment-service-erd.drawio` — ERD-діаграми. Відкрийте їх у [diagrams.net](https://app.diagrams.net/). ERD Payments & Feedback показує цільову модель і не означає, що відповідні API вже реалізовані.

## Лабораторна №5: Aspire, Gateway та Aggregator

`Platform.AppHost` оркеструє PostgreSQL, MongoDB, Redis, три API, `Aggregator` і `ApiGateway`. Інфраструктурні ресурси запускаються перед API; Aggregator чекає на Orders і Reviews, Gateway — на всі сервіси. Gateway слухає фіксований порт `5000`.

### Запити через Gateway

| Метод і шлях | Призначення |
|---|---|
| `GET /api/catalog/events` | Проксі до Event Catalog (`/api/events`) |
| `GET /api/orders/reservations/{id}` | Проксі до Ticketing (`/api/reservations/{id}`) |
| `GET /api/reviews?eventPublicId=...` | Проксі до Reviews |
| `GET /api/aggregator/orders/{id}/full` | Бронювання, відповідні події та відгуки з частковою відповіддю |
| `GET /api/aggregator/grpc/{reservationId}/{eventId}/{eventPublicId}` | Паралельний запит до трьох gRPC сервісів із частковою відповіддю |

YARP використовує логічні імена Aspire для пошуку адрес сервісів. Gateway приймає або генерує `X-Correlation-Id`, повертає його у відповіді та передає далі. Трасування окремо зберігає W3C TraceId. Серверні логи містять метод, шлях, маршрут, статус, тривалість і IP клієнта; недоступний upstream повертає помилку Gateway і записується як попередження.

Aggregator паралельно отримує каталог і відгуки для подій у бронюванні. Недоступний сервіс додає елемент у `Warnings`, доступні дані повертаються зі статусом `200`. Поля з `null` не серіалізуються. Клієнтські HTTP виклики мають тайм-аут 4 секунди й автоматично передають correlation ID.

`Platform.ServiceDefaults` задає service discovery, спільний Redis distributed cache та in-memory кеш L1, OpenTelemetry для ASP.NET Core, HttpClient, Npgsql/SQL і MongoDB, а також компактні структуровані Serilog логи в консоль і Aspire Dashboard через OTLP. Cache-aside використовує 30-секундний L1 і 2-хвилинний Redis L2; зміни подій і квитків видаляють відповідні ключі після запису з журналюванням причини. Метрики `cache.hits` (з рівнем L1/L2) та `cache.misses` доступні через Meter `EventPlatform.Caching`. `/health` перевіряє доступність відповідної бази, `/alive` — liveness процесу.

Контракти `catalog.proto`, `ticketing.proto` і `reviews.proto` лежать у `Protos` відповідних API та згенеровані як серверні контракти; копії клієнтів розміщені в `Platform.Aggregator/Protos`. Кожен сервіс публікує відповідний gRPC adapter, а Aggregator реєструє типізовані клієнти через Aspire service discovery. Для перевірки інфраструктури кешу перегляньте Redis у Dashboard та повторіть `GET /api/ticket-types/{id}` або `GET /api/events/{id}`: другий запит має збільшити cache hit. Записи у відповідні API очищують кеш.

Для ручної перевірки запустіть AppHost командою з розділу «Швидкий запуск», переконайтеся в Dashboard, що всі ресурси `Running`, і викличте наведені вище маршрути через `http://localhost:5000`. Для трасування агрегованого запиту використовуйте `GET /api/aggregator/orders/{id}/full`; зупинка одного upstream має повертати доступну частину відповіді з попередженням.

## Лабораторна №7: Резильєнтність, метрики та Health Checks

У Лабораторній №7 платформу розширено механізмами resilience (Polly через .NET Aspire), бізнес-метриками через OpenTelemetry Meter API та дворівневими health checks (liveness/readiness).

### 1. Обґрунтування параметрів політик клієнтів в Aggregator

| Клієнт | Критичність | Retry політика | Circuit Breaker | Таймаути (спроба / загальний) | Обґрунтування вибору параметрів |
|---|---|---|---|---|---|
| **CatalogApiClient** (HTTP) | Критичний | 3 повтори, експоненційна затримка від 1 с, Jitter, лише безпечні методи (`DisableForUnsafeHttpMethods = true`) | Чутливий breaker: `FailureRatio = 0.3` (30%), `SamplingDuration = 10 с`, `MinimumThroughput = 3`, `BreakDuration = 5 с` | 3 с на спробу / 20 с загальний | Каталог подій є основним критичним сервісом платформи. Без даних події замовлення не має сенсу. Тому задано більше спроб (3) та чутливіший breaker (30% помилок), щоб швидше зафіксувати деградацію. Загальний таймаут (20 с) значно перевищує суму таймаутів спроб із затримками. |
| **ReviewsApiClient** (HTTP) | Некритичний | 1 повтор, експоненційна затримка від 500 мс, Jitter, лише безпечні методи | Менш чутливий / fail-fast: `FailureRatio = 0.5` (50%), `SamplingDuration = 6 с`, `MinimumThroughput = 2`, `BreakDuration = 10 с` | 1.5 с на спробу / 4 с загальний | Відгуки є допоміжною (некритичною) інформацією для замовлення. У разі недоступності сервісу відгуків агрегатор повертає часткову відповідь із попередженням. Короткий таймаут (1.5 с/4 с) та лише 1 повтор запобігають затримці для клієнта (fast partial response). |
| **OrdersApiClient** (HTTP) | Критичний | Standard Resilience Handler (3 повтори від 2 с з експоненційним jitter) | За замовчуванням (`FailureRatio = 0.1` при 100 запитах або 30 с) | 10 с / 30 с | Успадковано глобальну політику `AddStandardResilienceHandler` із `Platform.ServiceDefaults` без нашарування обробників. |
| **CatalogGrpc / TicketingGrpc** (gRPC) | Критичний | `MethodConfig.RetryPolicy`: `MaxAttempts = 3`, `InitialBackoff = 0.5 с`, `MaxBackoff = 2 с`, `BackoffMultiplier = 1.5`, статуси: `Unavailable`, `DeadlineExceeded` | gRPC канал керує статусами відмов | Дедлайн виклику 4 с | gRPC повертає HTTP 200 навіть при збоях, тому стандартний HTTP handler не обробляє gRPC-статуси. Для gRPC-клієнтів налаштовано нативну `RetryPolicy` через `ServiceConfig` каналу. |
| **ReviewsGrpc** (gRPC) | Некритичний | `MethodConfig.RetryPolicy`: `MaxAttempts = 2`, `InitialBackoff = 0.2 с`, `MaxBackoff = 1 с`, `BackoffMultiplier = 1.5`, статус: `Unavailable` | gRPC канал | Дедлайн виклику 4 с | Швидкий retry для некритичного gRPC сервісу. |

### 2. Graceful Degradation для Redis
- Всі операції читання/запису/видалення з Redis обгорнуто в блоки `try/catch` у `Platform.ServiceDefaults/Caching/HybridCache.cs` та у сервісах (`Ticketing.Bll.Caching.TicketingCacheService`, `EventCatalog.Bll.Caching.EventCatalogCacheService`).
- При збої Redis помилка логується як `Warning` (`Redis cache read failed for {CacheKey}; falling back to database query (graceful degradation)`).
- Запит **не падає**: сервіс прозоро читає дані напряму з бази даних (PostgreSQL/MongoDB). Повторне підключення автоматично відновлюється Aspire-інтеграцією.

### 3. Бізнес-метрики (OpenTelemetry Meter API)
- У кожному сервісі реалізовано Singleton-клас метрик, зареєстрований через `IMeterFactory`:
  - `Ticketing.Api.Metrics.OrdersMetrics` (Meter `Orders.Api`):
    - Лічильники: `orders.created`, `orders.confirmed`, `orders.cancelled` із тегом `order.status`.
    - Гістограма: `orders.duration` (в мс, фіксує тривалість і для успішних, і для невдалих операцій із тегами `operation` та `result`).
    - Gauge: `orders.awaiting_validation` (`ObservableGauge` для відстеження кількості активних замовлень у процесі підтвердження, без висококардинальних ID).
  - `EventCatalog.Api.Metrics.CatalogMetrics` (Meter `Catalog.Api`):
    - Лічильники: `catalog.events.created`, `catalog.events.published`.
    - Гістограма: `catalog.operation.duration`.
    - Gauge: `catalog.events.active`.
  - `Reviews.Api.Metrics.ReviewsMetrics` (Meter `Reviews.Api`):
    - Лічильник: `reviews.created` із тегом `rating`.
    - Гістограма: `reviews.operation.duration`.
    - Gauge: `reviews.total`.
- Метричні простори зареєстровано в `Platform.ServiceDefaults/Extensions.cs`:
  `metrics.AddMeter("Polly")`, `metrics.AddMeter("Orders.Api")`, `metrics.AddMeter("Catalog.Api")`, `metrics.AddMeter("Reviews.Api")`, `metrics.AddMeter("EventPlatform.BusinessMetrics")`.

### 4. Health Checks та оркестрація в Aspire
- **Liveness** (`/health/live`, `/alive`): перевіряє виключно стан процесу (< 100 мс, тег `"live"`). У разі збою оркестратор перезапускає контейнер.
- **Readiness** (`/health/ready`, `/ready`, `/health`): перевіряє зовнішні інфраструктурні залежності (тег `"ready"`):
  - **PostgreSQL**: `SELECT 1;` через `PostgreSqlHealthCheck` із таймаутом 5 с (теги: `database`, `ready`).
  - **MongoDB**: ping-команда через `MongoDbHealthCheck` із таймаутом 5 с (теги: `database`, `ready`).
  - **Redis**: перевірка кешу через `RedisHealthCheck`. У разі недоступності повертає статус **`Degraded`**, а не `Unhealthy`, оскільки кеш є опціональним компонентом.
  - **gRPC Health Checking Protocol**: сервіси підключають `AddGrpcHealthChecks` і публікують ендпоінт через `MapGrpcHealthChecksService`. Aggregator реалізує `GrpcServiceHealthCheck` на базі `Health.HealthClient` із дедлайном 2 с і конвертацією `RpcException` у стан `Unhealthy`.
  - Ендпоінти повертають деталізований JSON із часом та статусом кожної залежності й доступні не лише в Development.
- **Aspire AppHost**: кожен проєкт налаштовано з `.WithHttpHealthCheck("/health")`. Завдяки цьому Aspire Dashboard показує реальний стан компонентів, а `WaitFor` очікує переходу залежності у стан `Healthy` перед запуском споживача.

## Лабораторна №8: Асинхронна подієва мікросервісна архітектура з RabbitMQ

У Лабораторній №8 платформу розширено асинхронною подійно-орієнтованою взаємодією між мікросервісами через RabbitMQ 7.x (.NET Aspire) з підтримкою розподіленого трасування OpenTelemetry, ідемпотентної обробки та Dead Letter Queue (DLQ).

### 1. Відповідність домену

| Плейсхолдер завдання | Фактична назва в проєкті | Тип ключа / Опис |
|---|---|---|
| `<Owner>` | `EventCatalog` | Сервіс каталогу подій (видавець інтеграційних подій) |
| `<owner>` | `catalog` | Ідентифікатор сервісу в токенах / чергах (`catalog-events`) |
| `<Entity>` | `Event` | Основна сутність каталогу |
| `<entity>` | `event` | Префікс у routing keys (`event.created`, `event.title_changed`, `event.renamed`) |
| `<SnapshotField>` | `Title` | Поле знімка назви (`EventTitleSnapshot` у Ticketing і Reviews) |
| `<SqlSvc>` | `Ticketing` (`orders-api`) | SQL-споживач (PostgreSQL / EF Core) |
| `<sql>` | `orders` | Назва споживача в чергах (`orders.catalog-sync`) |
| `<MongoSvc>` | `Reviews` (`reviews-api`) | NoSQL-споживач (MongoDB) |
| `<mongo>` | `reviews` | Назва споживача в чергах (`reviews.catalog-sync`) |
| `<StatusEntity>` | `Reservation` | Сутність статусу в замовленнях (`reservation.status_changed`) |

### 2. Топологія RabbitMQ

- **Exchanges**:
  - `catalog-events` (Topic, durable) — публікація подій зміни подій у каталозі.
  - `orders-events` (Topic, durable) — публікація подій замовлень/бронювань.
- **Робочі черги**:
  - `orders.catalog-sync` (durable, binding: `event.*`, `product.*`, аргумент: `x-dead-letter-exchange = orders.catalog-sync.dlx`).
  - `reviews.catalog-sync` (durable, binding: `event.*`, `product.*`, аргумент: `x-dead-letter-exchange = reviews.catalog-sync.dlx`).
- **Dead Letter Exchanges (DLX) та DLQ**:
  - Для ізоляції відхилених повідомлень між сервісами використано **окремий Fanout DLX на кожного споживача**:
    - `orders.catalog-sync.dlx` (Fanout, durable) → черга `orders.catalog-sync.dlq`.
    - `reviews.catalog-sync.dlx` (Fanout, durable) → черга `reviews.catalog-sync.dlq`.
  - Це запобігає дублюванню невалідних повідомлень одного споживача в DLQ іншого.
- **Декларативність**:
  - Топологія повністю описується у коді (`Platform.EventBus.Topology.Topology.DeclareTopologyAsync`) за допомогою асинхронних викликів `ExchangeDeclareAsync`, `QueueDeclareAsync`, `QueueBindAsync` і автоматично застосовується споживачами та видавцем під час старту.

### 3. Публікація та формат подій

- Усі події — незмінні `record`-типи (`IntegrationEvent`):
  - `EventTitleChangedEvent`, `EventRenamedEvent`, `EventCreatedEvent`, `EventDeletedEvent`, `EventStatusChangedEvent`.
  - Для сумісності з автоперевіркою реалізовано також `ProductPriceChangedEvent`, `ProductPriceChangedIntegrationEvent`, `ProductRenamedEvent`, `ProductCreatedEvent`.
- `IEventPublisher` (`RabbitMqEventPublisher`):
  - Серіалізація в JSON із camelCase (`JsonDefaults.Options`).
  - Persistent-доставка (`Persistent = true`).
  - Метадані: `MessageId = EventId`, `Type = typeof(T).Name`, заголовки `x-correlation-id`, `x-schema-version = 1`.
  - Наскрізний traceparent інжектується через `TracePropagation.Inject`.
- Гарантія збереження:
  - Публікація виконується **виключно після успішного збереження в БД** (`await unitOfWork.ExecuteInTransactionAsync(...)` або `await unitOfWork.SaveChangesAsync()`), ніколи до коміту і не в блоці `catch`.
  - `// TODO(outbox)`: Для абсолютної гарантії доставки рекомендовано Transactional Outbox (поточне обмеження: у разі аварійного падіння процесу між комітом транзакції в БД та викликом `BasicPublishAsync` повідомлення може не опублікуватися).

### 4. Споживання подій та ідемпотентність

- Споживачі реалізовані як `BackgroundService` (`CatalogEventsConsumer`) з ручним підтвердженням:
  - `BasicQos(prefetchSize: 0, prefetchCount: 10, global: false)`.
  - `BasicConsumeAsync(..., autoAck: false)`.
- **Ідемпотентність**:
  - У `Ticketing` (PostgreSQL): таблиця `processed_events` з первинним ключем `event_id (UUID)`. Перевірка та збереження `EventId` виконуються в одній транзакції Unit of Work з оновленням бізнес-даних. Повторні повідомлення ігноруються (`idempotent skip`).
  - У `Reviews` (MongoDB): колекція `processedEvents` з унікальним `_id = eventId.ToString()`.
- **Реплікація даних за політикою Лаб. 01**:
  - При зміні назви події оновлюється знімок `TicketType.EventTitleSnapshot` у наявних типах квитків та `event_catalog_copies`.
  - **Історичні знімки цін та назв у `ReservationItems` не змінюються** (фіксуються на момент бронювання).
  - У `Reviews` оновлюється поле `EventTitleSnapshot` в усіх документах відгуків для цієї події через MongoDB `UpdateMany`.

### 5. Обробка помилок та розподілене трасування

- **Розподілене трасування**:
  - `ActivitySource "Platform.Messaging"` зареєстровано в `Platform.ServiceDefaults`.
  - Видавець інжектує W3C traceparent у заголовки; споживач відновлює контекст через `TracePropagation.Extract` та створює `ActivityKind.Consumer` з тегами `messaging.system = "rabbitmq"` і `messaging.destination.name`.
  - В Aspire Dashboard видно єдиний trace: `HTTP (Gateway/Client) → Publish (Catalog) → Consume (Ticketing/Reviews) → Database Query`.
- **Повторні спроби (Retry) та Dead Letter Queue (DLQ)**:
  - Помилки десеріалізації (невалідний JSON): одразу відхиляються `BasicNackAsync(requeue: false)` та прямують до DLQ.
  - Тимчасові помилки (БД, мережа): лічильник `x-retry-count` збільшується, публікується копія, а оригінал підтверджується (`BasicAckAsync`).
  - Після 3 невдалих спроб (`MaxRetries = 3`): `BasicNackAsync(requeue: false)` перенаправляє повідомлення через DLX до DLQ.
  - Усі спроби та переходи логуються зі структурованим контекстом (`EventId`, `RoutingKey`, `CorrelationId`, `RetryCount`).

## Лабораторна №9: Ідентифікація та авторизація

- `Services/Auth/Auth.Api/` надає ASP.NET Identity, окрему SQL Server базу `IdentityDb`, реєстрацію, вхід, підтвердження email, відновлення пароля та ротацію refresh-токенів (7 днів у HttpOnly cookie). JWT містить ролі й окремі `scope` claims.
- `Platform.IdentityServer/` використовує базу користувачів Auth та окремі бази `IdentityServerConfigurationDb` і `IdentityServerGrantsDb` для EF Configuration і Persisted Grant stores. Налаштовані OIDC ресурси, scopes, клієнти Postman, Swagger PKCE та service-to-service Client Credentials. Сервіс включений в Aspire і доступний через Gateway під `/identity`; його JWT підписуються асиметричним ключем.
- Gateway і API приймають JWT від Auth.Api, IdentityServer та налаштованого Keycloak, перевіряючи issuer, audience, підпис і строк дії; Gateway захищає маршрути сервісів та проксить IdentityServer/Auth API.
- Payments застосовує окремі permission policies `payments.read`, `payments.process` і `payments.refund`; роль Admin має доступ до всіх трьох, звичайний користувач — лише до читання.
- `infra/keycloak/realm/` містить realm import для окремого Docker Compose запуску. Demo-користувачі мають тимчасовий пароль лише для локальної розробки; змініть його перед використанням. Скопіюйте `.env.example` у `.env`, задайте випадкові паролі та запустіть `docker compose --env-file .env up -d` із каталогу `infra/keycloak`.
- Pulumi-проєкт у `infra/keycloak/` керує ресурсами Keycloak через офіційний provider: realm, API resource servers, scopes, рольові permission policies, OIDC clients, ролі та користувачів. Payments scopes дозволені лише ролі `admin`; для решти API `admin` і `manager` мають запис, `user` і `guest` — читання. Спершу запустіть Aspire і виконайте `npm ci`, `pulumi stack init dev`; задайте `keycloak:url` як `http://localhost:8080`, `keycloak:username` як `admin`, а секрети `keycloak:password` та `demoPassword` через `pulumi config set --secret`; потім виконайте `pulumi up`. Пароль провайдера має збігатися з `Parameters:keycloak-admin-password` AppHost.



## Розгортання в Kubernetes

### Частина 1. Маніфести Aspirate

AppHost визначає ресурси `auth-api`, `identity-server`, `payments-api`, `catalog-api`, `orders-api`, `reviews-api`, `aggregator-api`, `api-gateway`, PostgreSQL, MongoDB, Redis, RabbitMQ, SQL Server та Keycloak. `Platform.AppHost/aspirate-output/` згенеровано Aspirate 9.1.0 з `Platform.AppHost/Program.cs` (`aspirate generate --skip-build`). Через недоступний Docker Engine образи не збиралися і не публікувалися; registry `localhost:5000` та tag `v1` — локальні значення-заглушки. Генерація виконана з вимкненою обробкою секретів і лише плейсхолдерами. Перед розгортанням замініть їх локально, налаштуйте registry і перевірте URI-змінні: Aspirate 9.1.0 не розпізнає частину `annotated.string` входів маніфесту Aspire 13. Для деталей див. `Platform.AppHost/aspirate-output/README.md`.

### Частина 2. Ручний деплой

Детальні команди побудови образів, створення Secrets, застосування ресурсів, перевірки й демонстрації наведено у [`deploy/k8s/README.md`](deploy/k8s/README.md). Точка входу — `kubectl port-forward service/gateway 8080:80`; шлях запиту: браузер/curl → локальний порт 8080 → Service `gateway` (80→8080) → Pod Gateway → DNS `catalog-api` → ClusterIP Service каталогу → Pod EventCatalog API → PostgreSQL `event_catalog`.

Для Production IdentityServer потрібен PFX-сертифікат підпису. Aspirate-манифест монтує зовнішній Secret `identityserver-signing` (ключ `signing.pfx`) у `/run/secrets/identityserver/signing.pfx` і очікує у Secret `identityserver-secrets` ключі `signing-certificate-password`, `postman-client-secret` та `aggregator-client-secret`. Ці Secrets і сертифікат не входять до репозиторію; створіть їх перед деплоєм.

| Ознака | Базові aspirate-output маніфести | Ручні `deploy/k8s` маніфести |
|---|---|---|
| Охоплення | Усі AppHost компоненти та інфраструктура | Gateway і каталог для демонстрації |
| Репліки | 1 у базовому шаблоні | 2 для Gateway і каталогу |
| Проби | Базові згенеровані конфігурації потрібно перевірити | `/health/live` і `/health/ready` |
| Імена | AppHost resource IDs, напр. `api-gateway` | `gateway`, `catalog-api` — DNS-імена Service |
| Секрети | Відсутні; додати через зовнішній secret provider | Створюються окремо через `kubectl create secret` |
| Ресурси/сховища | Потрібно налаштувати під кластер | Не задані; навчальний мінімальний приклад |

### Частина 3. ConfigMap і Secret

`deploy/k8s/configmap.yaml` містить середовище Production та DNS-адреси кластерів, які реально використовує YARP (`catalog-api`, `orders-api`, `reviews-api`, `aggregator-api`, Auth, IdentityServer і Payments). Паролі БД та JWT не зберігаються в маніфестах: створіть Secrets за прикладами з `deploy/k8s/README.md`. Secret Kubernetes використовує Base64 за замовчуванням, що саме по собі не є шифруванням.


