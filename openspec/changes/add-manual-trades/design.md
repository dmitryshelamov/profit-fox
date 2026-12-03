# Design

## Context

Мотив и решения владельца — в proposal.md, «Why». Что есть в коде на `main` (2c2ddf01):

- `Trade` (`Domain/Entities/Trades/Trade.cs`) держит идею обязательными полями: `IdeaId`, `StrategyId`, `Strategy`,
  `Version`, `Timeframe`, `IdeaMoment`, `IdeaUntil`, `Until`, `IdeaEntry` — все `required`, не `null`. `IdeaStop`,
  `LossLimit`, `Target`, `IdeaAfter`, `TradingAfter` — `null` допускают. Понятия «без срока» нет нигде: ни в домене, ни
  в таблице (`until timestamptz NOT NULL`), ни в Worker'е, ни во фронтенде.
- Таблица `trades` (миграция `202611280006_create_trades.cs` и последующие): `idea_id`, `strategy_id`,
  `strategy_name`, `strategy_version`, `timeframe`, `idea_moment`, `idea_until`, `until`, `idea_entry` — `NOT NULL`;
  внешнего ключа на `ideas` нет; `trades_holding_ux (account_id, symbol)` по держащим пару состояниям;
  `stop_source IN ('idea','limit','hand')`. Доступ — Dapper, строки и `ToDomain` — `TradeRows.cs`; `ToDomain` бросает
  на пустом таймфрейме. Последняя миграция — `202612030001_create_pump_tables.cs`.
- Вход: `OpenTradeCommand(IdeaId, AccountId, Amount)` → `EntryContextReader.ReadAsync` (от идеи берёт только
  `Symbol` и биржу) → `EntryCalculator.Count(EntryInput)` → `ITradeRepository.OpenAsync` (пределы под замком входа).
  `EntryInput` несёт `Idea`; `Count` берёт из неё сторону, уровни (`Levels`: стоп и цель — доли от цены идеи), срок и
  проверки `idea`, `time`, `levels`. Стоп — `ProtectiveStop.Of(side, price, ideaStop, maxLoss, tick)`: стоп идеи, если
  он не дальше предела, иначе предел (`StopSource.Idea` / `Limit`).
- Расчёт входа — `POST /api/trades/preview` (`PreviewEntryQuery`), вход — `POST /api/trades`; ответ —
  `EntryPreviewResponse` / `TradeResponse`.
- После входа: `Trade.Recount` → `RiskStop` пересчитывает стоп от `ClickPrice` и `IdeaStop` при смене предела;
  `DropHandStop` возвращает стоп руками к «Риску» через тот же `RiskStop`; стоп руками — `StopSource.Hand`.
- Срок: `Trader.cs:493` и `TradeEventHandler.AddTimeClose` закрывают при `trade.Until <= now`; `Trader.cs:812` перед
  отправкой входа отказывает, если `trade.Until - now < risk.ExpiryMargin`. Смена срока — `MoveTradeEndCommand`
  (`PUT /api/trades/{id}/until`) → `Trade.MoveEnd` (не ближе `EndMargin` = минута).
- Пределы, убыток дня, стоп-кран (`CountersAsync`, `DayAsync`, `TradeHaltRepository`) считают по бирже, состоянию и
  паре — идея им не нужна. «Скрыть пары в сделке» (`IdeaRepository.cs:244`) — по символу. Пометка «в сделке» у идеи
  (`ByIdeasAsync`) — по `idea_id`. Итог идеи в списке сделок — `LEFT JOIN ideas`. Числа идей, журнал, баллы и
  калибровка меток таблицу `trades` не читают.
- Фронтенд: страница пары `pages/market/PairPage.tsx` (`PairHeader` у строки 148) — входа на ней нет; диалог входа
  по идее `pages/trades/EntryDialog.tsx`; причины недоступности входа без биржи — `entryBlock` в `TradeCell.tsx`;
  строки «Сделок» — `tradeColumns.tsx` (стратегия, `pairPlace` с `timeframe` и `idea`, остаток до `until`), окно —
  `TradeWindow.tsx` (`EndEditor` с «Срок идеи»), стоп — `Protection.tsx` (поле «Стоп идеи»).
- В работе, не на `main`: `add-to-trade` и `add-trade-events` (оба меняют сделки Bybit). Это изменение от них не
  зависит; что сольётся вторым, разрешает конфликты в `Trade.cs`, `TradeRows.cs` и `TradeWindow.tsx`.

## Goals / Non-Goals

**Goals:**

- Ручная сделка идёт тем же путём, что сделка по идее: та же запись до отправки, тот же Worker, те же пределы,
  стоп-кран, сверка, план прибыли, окно сделки.
- Сделка по идее ведётся и считается как до изменения: прежние тесты не меняют ожиданий.
- Ручная сделка нигде не притворяется идеей: поля идеи у неё пусты, а не заполнены заглушкой.

**Non-Goals:**

- Ручной вход по акциям Т-Инвест (сделки акций и `ShareTrader` не меняются, кроме чтения обнуляемого `Until`).
- Лимитные заявки, вход по цене, своё плечо у ручной сделки.

## Decisions

### 1. Ручная сделка — `Trade` с пустыми полями идеи

Поля идеи у `Trade` становятся `null`-допускающими: `IdeaId`, `StrategyId`, `Strategy`, `Version`, `Timeframe`,
`IdeaMoment`, `IdeaUntil`, `IdeaEntry`. `Trade.Manual => IdeaId is null`. Инвариант конструктора/фабрики: у сделки по
идее все они заданы, у ручной — все пусты, и ручная — только Bybit. Срок `Until` становится `DateTimeOffset?`: пусто —
сделка без срока; у сделки по идее он всегда задан.

Миграция `202612030101_allow_manual_trades`: `DROP NOT NULL` у `idea_id`, `strategy_id`, `strategy_name`,
`strategy_version`, `timeframe`, `idea_moment`, `idea_until`, `until`, `idea_entry`; ограничения
`trades_idea_fields_check` — либо все поля идеи заданы, либо все пусты; `trades_manual_check` —
`idea_id IS NOT NULL OR exchange = 'bybit'`; `trades_until_check` — `idea_id IS NULL OR until IS NOT NULL`. Строки до
миграции — все по идее, им ничего не нужно. `TradeRows.ToDomain` читает пустой таймфрейм как `null`.

Почему не заглушки («идея» с нулевым id, срок 9999 год): заглушки пролезают в итог идеи, в сортировку по сроку и в
окно («срок через 8000 лет»), и каждое место всё равно надо учить их узнавать.

Почему не отдельная сущность: всё, что после входа (Worker, сверка, план, стоп руками, окно), уже работает с `Trade`;
копировать это ради отсутствия идеи — дороже, чем сделать поля пустыми.

### 2. Введённый стоп живёт в `IdeaStop`

Стоп, введённый в окне входа, сделка помнит в `IdeaStop` — «стоп при входе»; источник — `StopSource.Idea`. Расчёт —
тот же `ProtectiveStop.Of(side, price, typedStop, maxLoss, tick)`; `Recount`, `RiskStop` и `DropHandStop` работают без
изменений и дают требования «Стоп ручной сделки» и «Стоп ручной сделки при смене предела». Слова: у ручной сделки
источник `idea` показывается как «ваш стоп» — это решает фронтенд по `manual`; API отдаёт прежнее `stopSource`.
Сообщение `DropTradeHandStop` без предела и без `IdeaStop` у ручной сделки говорит «стопа при входе нет».

Почему не `StopSource.Hand`: стоп руками предел не ограничивает и не пересчитывает, а владелец выбрал «стоп дальше
предела урезается до предела, как у сделок по идее».

### 3. Расчёт и вход без идеи

`EntryInput` получает вместо `Idea` описание входа: `EntryIntent(Symbol, Side, Stop?, Target?, Until?, Idea?)`. Для
входа по идее `EntryIntent.Of(idea)` даёт прежние значения (уровни — `Levels(idea)`, срок — срок идеи), и `Count`
делает ровно то, что делал. Для ручного — уровни и срок из запроса, `Idea` пуста, и:

- проверки `idea` и `time` (срок идеи) не входят в список; `levels` проверяет, что введённый стоп по убыточную сторону
  от цены, а цель — по прибыльную (тексты «стоп лонга выше цены», «цель шорта выше цены»); новая проверка `until` —
  срок не ближе `Trade.EndMargin` от текущего момента, нет срока — пройдена;
- `IdeaEntry`, `IdeaTarget` в `EntryCalculation` — `null`, `Until` — введённый срок или `null`;
- остальные проверки (`limits`, `halt`, `trader`, `pair`, `key`, `margin`, `oneWay`, `pairTrade`, `position`,
  `amount`, `open`, `total`, `minimum`, `leverage`, `liquidation`, `free`) и план прибыли — без изменений.

`EntryContextReader.ReadManualAsync(symbol, side, accountId, amount, stop, target, until)` читает то же, что
`ReadAsync`, без идеи; пара, которой нет среди бессрочных пар Bybit, — `KeyNotFoundException` (404).
`PreviewManualEntryQuery` и `OpenManualTradeCommand` — рядом с `PreviewEntryQuery` и `OpenTradeCommand`; запись сделки
и заявки входа — тот же `OpenAsync`.

API: `POST /api/trades/manual/preview` и `POST /api/trades/manual` с телом
`ManualEntryRequest(string Symbol, string Side, Guid? AccountId, decimal? Amount, decimal? Stop, decimal? Target,
long? Until)`; ответы — те же `EntryPreviewResponse` (поля идеи и `until` — `null`) и `TradeResponse`, отказы — те же
коды (404, 422 `EntryRefusedResponse`, 502, 503). `side` не `long`/`short` — 422.

Почему не одно `POST /api/trades` с необязательным `ideaId`: у ручного входа другие обязательные поля и другие ошибки
запроса; два контракта проще проверить и описать в OpenAPI.

### 4. Срок может отсутствовать

- `Trader` и `TradeEventHandler.AddTimeClose` закрывают по сроку только при `Until is { } until && until <= now`.
- Проверка перед отправкой входа (`Trader.cs:812`) у сделки без срока срок не проверяет.
- `ShareTrader` читает `Until.Value`: у акций срок всегда есть (ограничение `trades_until_check`).
- `MoveTradeEndCommand(Id, Until?, TradingAfter?)` для Bybit: `Until` задан — `MoveEnd`, как сейчас (ручной сделке без
  срока тоже); новое поле запроса `clear = true` — `Trade.ClearEnd()`: только у ручной сделки в «Открыта», у сделки по
  идее — `TradeConflictException` «срок сделки по идее убрать нельзя». Тело `PUT /api/trades/{id}/until` получает
  `clear`; `until` и `clear` вместе — 422.

### 5. Чтение и показ

- `TradeResponse`: `ideaId`, `strategy`, `version`, `timeframe`, `ideaMoment`, `ideaUntil`, `ideaEntry`, `until`
  становятся `nullable`; новое `manual: bool`. Итог идеи у ручной сделки и так `null` (`LEFT JOIN`).
- Сортировка списка по `left` — `t.until NULLS LAST` в обе стороны; по `strategy` — `t.strategy_name NULLS LAST`.
- `GET /api/trades` получает необязательный `symbol`: только сделки этой пары. Страница пары берёт им держащую пару
  сделку для метки «в сделке».
- Ссылка с ручной сделки на график — `/market/{symbol}?timeframe=1h` без `idea`.

### 6. Фронтенд

- `PairHeader`: у пары Bybit — «Лонг» и «Шорт»; недоступность — `entryBlock(state, reading)` из `TradeCell.tsx`
  (стоп-кран, пределы, аккаунты, Worker); держащая сделка пары — метка «в сделке», клик — окно сделки
  (`/trades?trade=<id>`).
- `ManualEntryDialog` в `pages/trades/`: поля стопа, цели, срока (местное время, шаг минута), аккаунта и суммы;
  расчёт — `useQuery` на `previewManualEntry` с теми же 5 с и задержкой ввода 300 мс, что `EntryDialog`; общие части
  (`Checks`, строки расчёта, кнопка) выносятся из `EntryDialog.tsx`, а не копируются. Вход — `openManualTrade`, после
  него сбрасываются кэши `trades`, `risk-state`, `ideas`, `pair-ideas`.
- `tradeColumns.tsx`: стратегия → «вручную» / «без идеи»; остаток срока → «без срока»; «срок изменён» только у сделки
  по идее; «Итог идеи» — «—»; `pairPlace` — без `idea`, `timeframe=1h`. `rowLabel` — без стратегии.
- `TradeWindow.tsx`: заголовок «вручную · без идеи · аккаунт»; без строки «Срок идеи»; `EndEditor` без «Срок идеи»,
  с «Без срока» у ручной; срок пуст — «без срока» и поле пустое. `Protection.tsx`: у ручной сделки поле «Стоп»
  вместо «Стоп идеи», источник `idea` — «ваш стоп».

## Risks / Trade-offs

- [Обнуляемые поля идеи задевают много мест: сортировки, строки, окно, генератор тестов] → ограничения в таблице и
  инвариант в домене ловят смесь; прежние тесты сделок по идее идут без правок ожиданий; тесты ручной сделки — на
  каждом месте из раздела «Чтение и показ».
- [Сделка без срока может висеть бесконечно] → её держат стоп на бирже, предел потери, стоп-кран и сверка; срок можно
  задать в окне. Это выбор владельца.
- [Конфликт слияния с `add-to-trade` и `add-trade-events`] → изменения в разных частях `Trade`; задача 1.1 сверяет
  базу, что сольётся вторым — правит конфликт и гоняет тесты обоих.
- [`IdeaStop` ручной сделки назван «стопом идеи» в коде] → комментарий у поля и у `Manual`; в API и на экране слово
  «ваш стоп».

## Migration Plan

Миграция добавляет только `DROP NOT NULL` и ограничения, которым удовлетворяют все прежние строки; откат — `SET NOT
NULL` возможен, пока нет ручных сделок. Выкатка обычная: API и Worker одним образом; Worker прежней версии ручных
сделок не увидит, потому что вход создаёт новый API.

## Open Questions

Нет: решения владельца — в proposal.md, мои — там же в «Мои решения».
