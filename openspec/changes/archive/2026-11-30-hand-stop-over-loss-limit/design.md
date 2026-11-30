# Design

## Context

Мотив и ответы владельца — в proposal.md, «Why». Что есть в коде на `main` (8900da9, после `edit-trade-stop-and-plan`):

- `Trade.Stop` и `Trade.StopSource` (`Idea`, `Limit`) — стоп сделки и откуда он. В базе `trades.stop_source text NOT NULL
  CHECK (stop_source IN ('idea', 'limit'))` (миграция `202611280006`), имена — `TradeNames.Of(StopSource)` и
  `TradeNames.Source(string)`, где всё, что не `idea`, читается как `Limit`.
- `Trade.IdeaStop` — стоп идеи при клике. `Trade.ChangeIdeaStop(ideaStop, percent, tickSize)` перезаписывает его ценой
  из окна и считает стоп через `StopBy(percent)`: ближний из стопа идеи и предела, стоп идеи по прибыльную сторону от
  клика — как есть. Без предела — стоп идеи. Изменившийся стоп получает `StopMoved = true`, `StopRefusal = null`.
- `Trade.Recount(percent, tickSize)` — пересчёт по пределу; его зовёт `Trader.LossLimitAsync` для `Pending` и `Open`,
  когда `trade.LossLimit != percent`. `PreviewLossLimitQuery` зовёт `StopBy` и пропускает сделки, у которых стоп не
  меняется.
- `ChangeTradeIdeaStopCommand`: открытая сделка, цена пары известна, стоп по убыточную сторону от неё, без предела —
  ближе половины пути до ликвидации; одна запись `ITradeRepository.ChangeAsync` под замком сделки; ответ `AtLimit`, если
  стоп встал на предел. `PUT /api/trades/{id}/stop` отвечает `TradeIdeaStopResponse(Trade, AtLimit)`.
- `Trader` (около строки 634): стоп, который к постановке цена уже прошла, закрывает сделку с причиной `Stop` для
  `StopSource.Idea` и `LossLimit` для остального.
- Безубыток: `ActiveStop` — ближний к цене из `Stop` и `BreakevenStop`; от `StopSource` не зависит.
- Фронтенд: `StopEditor` в `frontend/src/pages/trades/Protection.tsx` — поле «Стоп идеи» по `trade.ideaStop`,
  предупреждение «дальше предела» по `trade.limitStop`; `stopCell` и `limitPercent` в `tradeColumns.tsx` пишут «по
  пределу N %» только для `stopSource === 'limit'`.

## Goals / Non-Goals

**Goals:**

- Один признак стопа руками, который видят пересчёт по пределу, предупреждение «Риска», причина закрытия и экран.
- Стоп идеи при клике остаётся у сделки, чтобы вернуть стоп к «Риску» без идеи.
- Путь на биржу прежний: запись в сделку, `StopMoved`, Worker ставит стоп. API на Bybit не ходит.

**Non-Goals:**

- Распознать сделки, у которых стоп идеи уже перезаписали окном до этого изменения.
- Стоп руками у сделки в «Ждёт входа».

## Decisions

### 1. Стоп руками — третий источник стопа, `StopSource.Hand`

Стоп руками — это `Trade.Stop` с `StopSource.Hand`; новой колонки нет. В базе — значение `hand` в `trades.stop_source`,
`TradeNames` пишет и читает `hand` явно (чтение неизвестного имени — исключение, а не `Limit`).

Альтернативы: колонка `hand_stop` рядом со `stop` — две цены одного стопа, их надо держать согласованными; булев флаг
`stop_by_hand` — источник стопа уже есть, и пометки, причина закрытия и предупреждение и так смотрят на него.

### 2. `Trade.SetHandStop` вместо `ChangeIdeaStop`

`SetHandStop(decimal stop, decimal tickSize)`: только `Open`, цена к шагу пары (`MidpointRounding.AwayFromZero`, как
сейчас), `Stop = цена`, `StopSource = Hand`; если стоп или источник сменились — `StopMoved = true`, `StopRefusal = null`.
`IdeaStop` и `LossLimit` не трогает. Возвращает, изменилось ли что-то. `ChangeIdeaStop` удаляется.

### 3. Пересчёт по пределу пропускает стоп руками

`StopBy(percent)` у сделки с `StopSource.Hand` возвращает `(Stop, Hand)` — стоп не меняется. `Recount(percent)` у такой
сделки только записывает `LossLimit = percent`, чтобы `Trader.LossLimitAsync` не пересчитывал её на каждом проходе, и не
ставит `StopMoved`. `PreviewLossLimitQuery` без правок пропускает её: новый стоп равен прежнему.

Альтернатива — фильтр в `Trader` и в запросе предупреждения: правило размазалось бы по двум местам, а `StopBy` уже общий
для обоих.

### 4. Возврат к «Риску» — `Trade.DropHandStop` и `DELETE /api/trades/{id}/stop`

`DropHandStop(decimal? percent, decimal tickSize)`: только `Open` со `StopSource.Hand`. С пределом — стоп и источник по правилу `StopBy`
для сделки без стопа руками (ближний из `IdeaStop` и `Capped(percent)`, стоп идеи по прибыльную сторону — как есть) и
`LossLimit = percent`; без предела — `IdeaStop` к шагу, источник `Idea`; без предела и без стопа идеи — отказ. Затем
`StopMoved = true`, `StopRefusal = null`.

Команда `DropTradeHandStopCommand`: сделки нет — 404; не `Open` или стоп не руками — 409; цена пары неизвестна — 409;
новый стоп не по убыточную сторону от последней цены — 409 «стоп по „Риску“ X уже за ценой Y». Проверка цены до записи,
как в команде стопа руками: закрывать сделку по рынку из-за кнопки возврата было бы неожиданно (мой выбор). Ответ —
`TradeResponse` окна.

Альтернатива — `PUT` с пустым стопом: путает «снять стоп руками» с ошибкой ввода.

### 5. Проверка стопа руками — граница ликвидации всегда

`SetTradeHandStopCommand` (переименованный `ChangeTradeIdeaStopCommand`): как сейчас — открытая сделка, известная цена,
стоп по убыточную сторону; отказ «Стоп должен быть ближе половины пути до ликвидации», если
`(ClickPrice − stop) × side / ClickPrice × 100 ≥ 100 / (2 × Leverage)` — теперь при любом пределе в настройках. Раньше при
пределе это давал `Capped` в `StopBy`. Отказ, а не стоп на границе: владелец ввёл цену, молча поставить другую — то, от
чего он отказался.

### 6. API

- `PUT /api/trades/{id}/stop`, `operationId` `SetTradeHandStop`, тело `{ "stop": 95 }`, ответ — `TradeResponse` окна.
  `TradeIdeaStopResponse` и `AtLimit` удаляются.
- `DELETE /api/trades/{id}/stop`, `operationId` `DropTradeHandStop`, ответ — `TradeResponse` окна.
- `stopSource` в `TradeResponse` — `idea`, `limit` или `hand`. `limitStop` окна остаётся в ответе: его больше не читает
  окно, но он не мешает; убрать — отдельная чистка.

### 7. Причина закрытия

`Trader`: стоп за ценой к постановке — `TradeCloseReason.Stop` для `Idea` и `Hand`, `LossLimit` только для `Limit`.

### 8. Хранение

Миграция `202611300002_add_trade_hand_stop`: заменить ограничение `CHECK` у `trades.stop_source` на `IN ('idea', 'limit',
'hand')`. `Down`: `UPDATE trades SET stop_source = 'idea' WHERE stop_source = 'hand'` и прежнее ограничение — стоп руками
после отката читается как стоп идеи и снова пересчитывается по пределу. Имя ограничения взять из `202611280006` или из
`pg_constraint` в тесте миграции.

### 9. Окно и список

- `StopEditor`: поле «Стоп идеи» — `trade.stop` при `stopSource === 'hand'`, иначе `trade.ideaStop`; «Сохранить стоп»
  недоступна, когда цена равна этому значению. Предупреждение «дальше предела» удаляется. Строка состояния: «ставится на
  бирже», отказ биржи — как сейчас. Кнопка «Вернуть к риску» — только при `stopSource === 'hand'`; отказ сервера — под
  полем, как у «Сохранить стоп».
- Источник стопа в окне и `stopCell`: «руками» для `hand`, рядом с «стоп идеи», «по пределу N %», «в ноль»; `limitPercent`
  не меняется.
- `frontend/src/api/trades.ts`: `setTradeHandStop` (бывший `changeTradeIdeaStop`) без `atLimit`, новый `dropTradeHandStop`;
  схема — из `/openapi/v1.json`.

## Risks / Trade-offs

- [Стоп руками дальше предела даёт убыток больше предела «Риска»] → это и есть просьба владельца; граница ликвидации
  остаётся, «Убыток за день» и стоп-кран считают и эти сделки.
- [Сделки, у которых стоп идеи перезаписали окном до изменения, ведутся по старому правилу] → по памяти о
  `edit-trade-stop-and-plan` кнопки стопа на реальном аккаунте ещё не использовали; задача 1.2 проверяет это на проде
  чтением API, найденные сделки владелец сохраняет в окне ещё раз.
- [Откат миграции превращает стоп руками в стоп идеи, и следующий проход пересчитывает его по пределу] → откат —
  только вместе с откатом образа; владелец видит это в «Открытых» по пометке.
- [`TradeNames.Source` раньше читал всё неизвестное как `Limit`] → явное `hand` и исключение на неизвестное; тест чтения
  строки с `hand`.

## Migration Plan

Миграция идёт с деплоем образа, как прежние: Worker и API на новом образе понимают `hand`. До первой постановки стопа
руками в базе `hand` нет, так что старый образ при откате читает базу без потерь. Откат после постановки — `Down`
миграции (решение 8).
