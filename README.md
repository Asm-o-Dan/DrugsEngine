# 💊 DrugsEngine — каталог лекарств и цен в аптеках

[![.NET 8.0](https://img.shields.io/badge/.NET-8.0-512BD4?style=flat&logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![Clean Architecture](https://img.shields.io/badge/Architecture-Clean%20%2F%20CQRS-blue)](https://blog.cleancoder.com/uncle-bob/2012/08/13/the-clean-architecture.html)
[![PostgreSQL](https://img.shields.io/badge/Database-PostgreSQL%20%2B%20pg__trgm-336791?style=flat&logo=postgresql&logoColor=white)](https://www.postgresql.org/)
[![Kafka](https://img.shields.io/badge/Messaging-Kafka%20outbox-231F20?style=flat&logo=apachekafka&logoColor=white)](https://kafka.apache.org/)
[![OpenTelemetry](https://img.shields.io/badge/Observability-OpenTelemetry-425CC7?style=flat&logo=opentelemetry&logoColor=white)](https://opentelemetry.io/)

Бэкенд, который собирает цены на лекарства с сайтов аптечных сетей («Доктор», «Столетник»), сводит один и тот же товар
из разных сетей в одну карточку и отдаёт веб-клиенту каталог: поиск с опечатками, цены по аптекам, аптеки на карте
и аналоги по действующему веществу и по смыслу.

Связанные репозитории: [DrugsEngine.Web](https://github.com/Asm-o-Dan/DrugsEngine.Web) (Next.js-клиент) и
[DrugsEnginePythonService](https://github.com/Asm-o-Dan/DrugsEnginePythonService) (эмбеддинги и векторный поиск, Qdrant).

---

## 🏛️ Архитектура

```mermaid
flowchart LR
    Sites[Сайты аптечных сетей] -->|ParsingWorker, раз в 6 ч| Parsers[Парсеры<br/>Доктор, Столетник]
    Parsers -->|MediatR-команды,<br/>своя DI-область на строку| DB[(PostgreSQL<br/>pg_trgm)]
    DB -->|DrugPublishWorker<br/>outbox по PublishedAt| Kafka[[Kafka]]
    Kafka --> Py[DrugsEnginePythonService<br/>эмбеддинги → Qdrant]
    Web[Веб-клиент] -->|/api/v1| API[ASP.NET Core API]
    API --> DB
    API -->|поиск по смыслу, аналоги| Py
```

Слои по **Clean Architecture**:

```
DrugsEngine/
├── Domain/           # сущности (Drug, DrugStore, DrugItem, …), Value Objects, валидаторы FluentValidation
├── Application/      # CQRS-команды и запросы (MediatR), контракты репозиториев, Unit of Work, каталог
├── Infrastructure/
│   ├── API/          # контроллеры v1 и OData, ProblemDetails, health checks
│   ├── Dal/          # EF Core: DbContext, конфигурации, репозитории, запросы каталога, обслуживание
│   ├── Parsing/      # парсеры сетей, фоновый ParsingWorker, сопоставление товаров (ProductKey)
│   ├── Kafka/        # продюсер и фоновый публикатор (outbox)
│   ├── SemanticSearch/, Geocoding/   # клиенты Python-сервиса и Nominatim
│   ├── Telemetry/, Middleware/       # OpenTelemetry, correlation id
│   └── Migrations/
├── Domain.Tests/     # доменная модель, валидаторы, парсинг страниц, продюсер Kafka
└── Api.Tests/        # интеграционные тесты API на настоящем PostgreSQL
```

---

## 🚀 Ключевые возможности

- **Поиск, который терпит опечатки**: ILIKE + триграммное сходство (pg_trgm), фасеты по производителю и стране;
  поиск по смыслу и аналоги — через векторный индекс Python-сервиса.
- **Один товар — одна карточка**: разные сети пишут название по-разному; ключ сопоставления (`ProductKey`)
  сводит их вместе, дубли объединяются без потери цен и избранного.
- **Надёжная загрузка данных**: каждая строка прайса сохраняется в своей DI-области, поэтому ошибка одной строки
  не портит остальные. Цена обновляет существующую запись, а не создаёт дубль.
- **Transactional outbox в Kafka**: препарат отмечается опубликованным, только когда брокер подтвердил доставку;
  если Kafka недоступна, ничего не теряется.
- **Наблюдаемость**: трейсинг OpenTelemetry (контекст W3C `traceparent` передаётся и в сообщения Kafka),
  метрики Prometheus, correlation id в логах, `/health/ready` с проверкой БД и Kafka.
- **Миграции, проверенные на разных историях базы**: чистая база, база после `main` и база после ветки каталога
  приходят к одинаковой схеме.

---

## 🛠️ Стек технологий

- **Платформа**: C# 12, .NET 8, ASP.NET Core
- **Данные**: PostgreSQL 16, EF Core 9 (Npgsql), pg_trgm
- **Архитектура**: Clean Architecture, CQRS (MediatR), Unit of Work, FluentValidation
- **Интеграции**: Apache Kafka (`Confluent.Kafka`), HTTP-клиенты Python-сервиса и Nominatim, OData (старый эндпоинт `api/Drug`)
- **Парсинг**: `HtmlAgilityPack`, `RestSharp` (паузы между запросами, ограниченные повторы, без повторов на 4xx)
- **Наблюдаемость**: OpenTelemetry (OTLP), Prometheus, Serilog
- **Тестирование**: xUnit, Moq, `WebApplicationFactory` + PostgreSQL
- **Инфраструктура**: Docker, Docker Compose

---

## 🌐 API для веб-клиента (v1)

Контракт — `DrugsEngine.Web/docs/API.md`. Ответы в camelCase, ошибки — `application/problem+json`.

| Метод | Путь | Что отдаёт |
|---|---|---|
| GET | `/api/v1/drugs/search?q&mode=exact\|semantic&sort&manufacturer&country&page&pageSize` | поиск с фасетами |
| GET | `/api/v1/drugs/suggest?q&limit` | подсказки |
| GET | `/api/v1/drugs/popular?limit` | препараты, доступные в наибольшем числе аптек |
| GET | `/api/v1/drugs/{id}` | карточка: цены по аптекам, описание из векторного индекса |
| GET | `/api/v1/drugs/{id}/analogs?limit` | похожие препараты (Python-сервис) |
| GET | `/api/v1/pharmacies?network&city&q`, `/api/v1/pharmacies/{id}` | аптеки с координатами и ассортиментом |
| GET | `/api/v1/stats` | статистика каталога |
| GET | `/health`, `/health/live`, `/health/ready`, `/metrics` | БД; живость процесса; БД и Kafka; метрики Prometheus |

Точный поиск — ILIKE + триграммное сходство (pg_trgm, терпит опечатки). Поиск по смыслу и похожие препараты —
HTTP API DrugsEnginePythonService; если он недоступен, эти эндпоинты отвечают 503, остальное работает.

## ⚙️ Конфигурация

Значения по умолчанию заданы в `Infrastructure/Configuration/Options.cs` (`appsettings.json` намеренно не хранится в git);
переопределяются через `appsettings.*.json` или переменные окружения (`Секция__Ключ`).

| Параметр | По умолчанию | Назначение |
|---|---|---|
| `ConnectionStrings__Default` | — (обязателен) | PostgreSQL |
| `Database__MigrateOnStartup` | `true` | применять миграции при старте |
| `Parsing__Enabled`, `Parsing__Interval` | `true`, `06:00:00` | фоновый сбор цен (не блокирует запуск API) |
| `Kafka__Enabled`, `Kafka__BootstrapServers` | `true`, `kafka:9092` | события о новых препаратах для векторизации |
| `SemanticSearch__BaseUrl` | пусто (выключено) | адрес Python-сервиса, например `http://embedding_service:8000/` |
| `SemanticSearch__MinScore`, `RelativeWindow`, `MinSimilarity` | `0.8`, `0.01`, `0.95` | пороги векторного поиска, подобраны для multilingual-e5-small на реальном каталоге |
| `Kafka__PublishAllOnStartup` | `false` | однократно переопубликовать весь каталог (например, после смены модели эмбеддингов) |
| `Kafka__PublishInterval` | `00:00:30` | как часто публикатор отправляет новые/изменённые препараты |
| `Kafka__Topic` | `drugs` | топик для препаратов |
| `OpenTelemetry__OtlpEndpoint` | пусто (без экспорта) | адрес OTLP-коллектора для трейсов, например `http://otel-collector:4317` |
| `Geocoding__Enabled`, `Geocoding__UserAgent` | `false`, пусто | координаты для аптек, у которых их нет на сайте (Nominatim, нужен User-Agent с контактом) |
| `Catalog__OfferMaxAge` | `3.00:00:00` | цена, которую парсер не видел дольше, считается снятой с продажи |

## 🕷️ Парсинг сети «Доктор»

- Источник — прайс `aptekadoktor.com/availability/?keyword=<буква>`: название, производитель/страна, дата обновления цены,
  цена и аптека (адрес, телефон, координаты в ссылке на карту). Часы работы — со страницы `/contact`.
- **Аптека определяется по телефону** (`DrugStore.ExternalKey`): номеров у аптек на сайте нет; внутренний номер
  назначается один раз и больше не меняется.
- **Фасовка — часть названия**: «№20» и «№50» — разные товары с разными ценами.
- Форма выпуска определяется по сокращениям в названии, действующее вещество — из скобок в конце названия
  («…№30(Пантопразол)»), только у лекарственных форм (`Infrastructure/Parsing/ProductNameAnalyzer.cs`).
- Страна, которой нет в справочнике ISO (например, «ПМР») или не указанная сайтом, сохраняется как неизвестная.
- Разбор страниц — чистые функции (`DoctorSiteParser`), покрыты тестами на фикстурах.

## 🕷️ Парсинг сети «Столетник» (100letnik.md)

- Список товаров — `sitemap-shop.xml` (~7,3 тыс. карточек), по каждой карточке — блок «Наличие в аптеках»:
  цена **в каждой аптеке** (может отличаться) и уровень остатка «Мало / Достаточно / Много» (`DrugItem.StockLevel`).
- Аптеки (~80 в 20 населённых пунктах) определяются по телефону; часы работы — со страницы `/kontakty/`.
- Координат на сайте нет — для карты включите геокодирование (`Geocoding__Enabled`, `Geocoding__UserAgent`).
- Полный проход ≈ число товаров × `Parsing__Stoletnik__RequestDelay` (по умолчанию 1 с, т. е. ~2 часа);
  `Parsing__Stoletnik__MaxProducts` ограничивает проход для проверки, `Parsing__Stoletnik__Enabled` отключает сеть.
- Разбор — чистые функции (`StoletnikSiteParser`), общие правила текста — `SourceText`.

## 📨 Публикация в Kafka

Препараты уходят на векторную индексацию через фоновый публикатор (`DrugPublishWorker`, transactional outbox по
`Drug.PublishedAt`): он отправляет новые и изменённые препараты и отмечает только те, доставку которых подтвердил брокер.
Если Kafka недоступна, ничего не теряется — отправка повторится на следующем круге.

## 🔗 Один товар в разных сетях

Сети пишут один товар по-разному («Нольпаза таб 20мг №30 (Пантопразол)» / KRKA и «Нольпаза 20мг №30 таб. (Пантопразол)» /
KRKA d.d. Novo mesto). `ProductKey` строит ключ из значимых слов, всех дозировок и объёмов, фасовки, формы выпуска
и производителя (`Drug.MatchKey`); при сохранении цены товар другой сети попадает в существующую карточку.

Правило консервативное: должны совпасть **все** части, иначе — две карточки. Ложное объединение показало бы цену чужого
товара, пропущенное — только лишнюю карточку. Варианты в скобках (цвет, вкус, артикул) различаются; МНН в скобках
в конце названия не учитывается. Без производителя или без дозировки/фасовки ключ не строится.

Ключи пересчитываются у всех препаратов при каждом старте (правило могло измениться); дубли объединяет `DrugMergeService` (`Catalog__MergeDuplicatesOnStartup`, по умолчанию `true`):
цены и избранное переносятся, при конфликте в одной аптеке остаётся более свежая цена.

## 🚦 Быстрый старт

### Локально
```bash
# PostgreSQL на localhost:5432 (postgres/postgres), база drugsengine
cd Infrastructure
ASPNETCORE_ENVIRONMENT=Development dotnet run      # миграции применятся сами; парсинг и Kafka в Development выключены
psql -h localhost -U postgres -d drugsengine -f ../scripts/dev-seed.sql   # демо-данные (по желанию)
```
Swagger: `http://localhost:5080/swagger` (в Development).

### Docker
```bash
docker compose up -d --build     # API на http://localhost:5080
```

## 🧪 Тесты

```bash
dotnet test DrugsEngine.sln
```

`Api.Tests` — интеграционные тесты API на настоящем PostgreSQL: каждый прогон создаёт временную базу, применяет миграции
и `scripts/dev-seed.sql`, Python-сервис подменяется фейком. Сервер задаётся `TEST_POSTGRES`
(по умолчанию `Host=localhost;Username=postgres;Password=postgres`).

---

## 📄 Лицензия
Распространяется под лицензией MIT. Автор: **Даниил Гандапас** ([@Asm-o-Dan](https://github.com/Asm-o-Dan)).
