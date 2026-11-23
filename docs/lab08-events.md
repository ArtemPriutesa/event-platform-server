# Лабораторна робота №08: Асинхронна подієва мікросервісна архітектура з брокером повідомлень (RabbitMQ)

## 1. Топологія RabbitMQ

Топологія побудована за принципом роз'єднання сервісів (decoupling) із використанням Topic Exchanges та ізольованих Fanout Dead Letter Exchanges (DLX) для кожного споживача.

```mermaid
flowchart LR
    subgraph Publisher ["Видавець (EventCatalog.Api)"]
        EventService["EventService (BLL)"]
        PublisherImpl["RabbitMqEventPublisher"]
        EventService -->|Після SaveChanges| PublisherImpl
    end

    subgraph Broker ["RabbitMQ Broker"]
        subgraph Exchanges ["Topic Exchanges"]
            CatalogEx["catalog-events (Topic)"]
            OrdersEx["orders-events (Topic)"]
        end

        subgraph Queues ["Черги споживачів"]
            OrdersQ["orders.catalog-sync (Durable, prefetch 10)"]
            ReviewsQ["reviews.catalog-sync (Durable, prefetch 10)"]
        end

        subgraph DLX ["Dead Letter Exchanges (Fanout)"]
            OrdersDLX["orders.catalog-sync.dlx"]
            ReviewsDLX["reviews.catalog-sync.dlx"]
        end

        subgraph DLQ ["Dead Letter Queues"]
            OrdersDLQ["orders.catalog-sync.dlq"]
            ReviewsDLQ["reviews.catalog-sync.dlq"]
        end

        CatalogEx -->|"event.*, product.*"| OrdersQ
        CatalogEx -->|"event.*, product.*"| ReviewsQ

        OrdersQ -->|"x-dead-letter-exchange"| OrdersDLX
        ReviewsQ -->|"x-dead-letter-exchange"| ReviewsDLX

        OrdersDLX --> OrdersDLQ
        ReviewsDLX --> ReviewsDLQ
    end

    PublisherImpl -->|BasicPublishAsync| CatalogEx

    subgraph ConsumerOrders ["Споживач Замовлень (Ticketing.Api)"]
        OrdersConsumer["CatalogEventsConsumer (BackgroundService)"]
        OrdersQ -->|BasicConsumeAsync| OrdersConsumer
        OrdersConsumer -->|Ідемпотентність + UoW| OrdersDB[(PostgreSQL ticketing)]
    end

    subgraph ConsumerReviews ["Споживач Відгуків (Reviews.Api)"]
        ReviewsConsumer["CatalogEventsConsumer (BackgroundService)"]
        ReviewsQ -->|BasicConsumeAsync| ReviewsConsumer
        ReviewsConsumer -->|processedEvents + UpdateMany| ReviewsDB[(MongoDB reviews)]
    end
```

### Обґрунтування вибору DLX
Для уникнення ситуації, коли спільний fanout-DLX дублює повідомлення в обидві DLQ, обрано стратегію **окремого Fanout DLX на кожного споживача**:
- `orders.catalog-sync.dlx` направляє непрацездатні повідомлення виключно в `orders.catalog-sync.dlq`.
- `reviews.catalog-sync.dlx` направляє непрацездатні повідомлення виключно в `reviews.catalog-sync.dlq`.
Це гарантує повну ізоляцію помилок між підсистемами та спрощує діагностику.

---

## 2. Список інтеграційних подій

Усі події реалізовані як незмінні `record`-типи, успадковані від базового `IntegrationEvent`, та містять `EventId` (UUID для ідемпотентності), `OccurredAt` (мітка часу в UTC) та `CorrelationId` (наскрізний ідентифікатор запиту).

| Подія | Routing Key | Exchange | Опис |
|---|---|---|---|
| `EventTitleChangedEvent` | `event.title_changed` | `catalog-events` | Зміна назви події в каталозі. Оновлює знімок назви у типах квитків (`TicketType.EventTitleSnapshot`) та в усіх відгуках (`Review.EventTitleSnapshot`). |
| `EventRenamedEvent` | `event.renamed` | `catalog-events` | Перейменування події. |
| `EventCreatedEvent` | `event.created` | `catalog-events` | Створення нової події з повними даними. |
| `EventDeletedEvent` | `event.deleted` | `catalog-events` | Видалення події за її ідентифікатором. |
| `EventStatusChangedEvent` | `event.status_changed` | `catalog-events` | Зміна статусу події (`DRAFT`, `PUBLISHED`, `FINISHED`, `CANCELLED`). |
| `ReservationStatusChangedEvent` | `reservation.status_changed` | `orders-events` | Зміна статусу бронювання в Ticketing. |
| `ProductPriceChangedEvent` | `product.price_changed` | `catalog-events` | Сумісність з шаблонами автоперевірки (ціна товару). |
| `ProductRenamedEvent` | `product.renamed` | `catalog-events` | Сумісність з шаблонами автоперевірки (перейменування товару). |

---

## 3. Приклади JSON-повідомлень у брокері

### 3.1. Зміна назви події (`EventTitleChangedEvent`)
```json
{
  "eventId": "a1b2c3d4-e5f6-7a8b-9c0d-1e2f3a4b5c6d",
  "occurredAt": "2026-11-23T20:30:00.1234567Z",
  "correlationId": "corr-8f92b7c4-0193",
  "eventPublicId": "550e8400-e29b-41d4-a716-446655440000",
  "eventName": "Tech Summit Kyiv 2026 Updated",
  "oldTitle": "Tech Summit Kyiv 2026",
  "newTitle": "Tech Summit Kyiv 2026 Updated"
}
```

### 3.2. Створення події (`EventCreatedEvent`)
```json
{
  "eventId": "b2c3d4e5-f6a7-8b9c-0d1e-2f3a4b5c6d7e",
  "occurredAt": "2026-11-23T20:31:00.0000000Z",
  "correlationId": "corr-9a01c8d5-1204",
  "eventPublicId": "7c9e6679-7425-40de-944b-e07fc1f90ae7",
  "title": "Cloud Native Days",
  "startsAt": "2026-12-01T10:00:00+02:00",
  "endsAt": "2026-12-02T18:00:00+02:00",
  "status": "PUBLISHED"
}
```

### 3.3. Заголовки повідомлення (BasicProperties.Headers)
```json
{
  "x-correlation-id": "corr-8f92b7c4-0193",
  "x-schema-version": 1,
  "x-retry-count": 0,
  "traceparent": "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01"
}
```

---

## 4. Обробка помилок та повторні спроби (Retries & DLQ)

1. **Некоректний JSON / несумісна схема**: повідомлення неможливо десеріалізувати, тому воно негайно відхиляється через `BasicNackAsync(requeue: false)` та потрапляє у відповідну DLQ через DLX без зайвих повторів.
2. **Тимчасові збої (Transient failures — збій БД, таймаут, мережевий збій)**:
   - Споживач зчитує заголовок `x-retry-count` (за замовчуванням 0).
   - Якщо `retryCount < 3`: публікується копія повідомлення з `x-retry-count = retryCount + 1`, а оригінал підтверджується (`BasicAckAsync`).
   - Якщо ліміт спроб (3) вичерпано: викликається `BasicNackAsync(requeue: false)`, і повідомлення перенаправляється брокером до DLX і потрапляє у DLQ.
