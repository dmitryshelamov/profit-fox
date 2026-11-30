# Tasks

Тесты бэкенда запускаются из `backend/`: `dotnet test ProfitFox.slnx`; фронтенда — из `frontend/`: `npm test`, `npm run
typecheck`, `npm run lint`, `npm run format:check`, `npm run build`. Каждая задача начинается с теста, который без неё
падает, и каждая группа заканчивается зелёным прогоном всех тестов своей части.

Порядок групп — порядок работы. Слои и папки — по README, «Слои». Макет — `mockups/24-trade-window-hand-stop.png`.
Настоящий Bybit и прод участвуют только в задачах 1.2 и 6.3 и только при владельце. Секреты не попадают ни в
репозиторий, ни в журнал, ни в вывод задач.

Сделка без стопа руками ведётся как до изменения: ожидания прежних тестов пересчёта по пределу, безубытка и сторожа
стопа не правятся. Тесты, которые проверяли перезапись стопа идеи окном и `AtLimit`, переписываются под стоп руками —
каждый такой тест назвать в «Открыто после применения». Если задача требует иного — остановиться и записать это там же.

## 1. База

- [x] 1.1 Снять базу до правок: `openspec validate hand-stop-over-loss-limit --strict`, сборка Release, тесты бэкенда и
  фронтенда, SHA-256 `/openapi/v1.json`. Проверить: числа и хэш записаны в разделе «База»; имена сценариев требований,
  которые дельты меняют, совпадают с `openspec/specs`.
- [ ] 1.2 Спросить владельца, сохранял ли он «Сохранить стоп» у открытых сделок на проде, и если да — у каких (design,
  Risks). Проверить: ответ — список пар или «нет» — записан в «Открыто после применения». Владельца нет — записать это
  там же и идти дальше.

## 2. Домен и хранение

- [x] 2.1 `StopSource.Hand`, `TradeNames` с явным `hand` и исключением на неизвестное имя (design, решение 1). Проверить
  тестами `TradeNames`: `hand` ↔ `Hand`, `idea`, `limit` как раньше, `foo` — исключение.
- [x] 2.2 `Trade.SetHandStop` вместо `ChangeIdeaStop` (design, решение 2). Проверить тестами `TradeIdeaStopTests`:
  сценарии spec `trade-risk` «Стоп ближе», «Стоп дальше, в пределе», «Стоп дальше предела», «Стоп в прибыли», «Стоп
  шорта», «Идея не меняется» (`IdeaStop` прежний); приведение к шагу цены; изменившийся стоп ставит `StopMoved` и
  очищает `StopRefusal`; тот же стоп — `false` без `StopMoved`; не `Open` — бросает.
- [x] 2.3 `StopBy` и `Recount` пропускают стоп руками (design, решение 3). Проверить тестами `TradeRecountTests`:
  сценарии «Стоп руками», «Предел сменили в настройках», «Предел расширили после стопа на пределе»; `Recount` у сделки
  со стопом руками пишет `LossLimit` и не ставит `StopMoved`; прежние тесты `Recount` зелёные без правок ожиданий.
- [x] 2.4 `Trade.DropHandStop` (design, решение 4). Проверить тестами: сценарии «Вернули к пределу», «Вернули к стопу
  идеи», «Предел после возврата»; без предела — `IdeaStop`; без предела и без стопа идеи — бросает; стоп не руками или
  не `Open` — бросает.
- [x] 2.5 Миграция `202611300001_add_trade_hand_stop`, `Up` и `Down` (design, решение 8). Проверить тестами
  `MigrationTests` и `TradeRepositoryTests`: сделка со стопом руками пишется и читается такой же; `Down` превращает
  `hand` в `idea`; запись `foo` в `stop_source` отклоняется базой.

## 3. Команды и Worker

- [x] 3.1 `SetTradeHandStopCommand` вместо `ChangeTradeIdeaStopCommand`, граница ликвидации при любом пределе (design,
  решение 5). Проверить тестами `Tests.Integration/Application/Commands/Trades`: сценарии требования «Проверка стопа
  идеи сделки» — все четыре; «Стоп идеи сменили»; цена пары неизвестна — отказ; тот же стоп — без записи; на биржу
  команда не ходит.
- [x] 3.2 `DropTradeHandStopCommand` (design, решение 4). Проверить тестами: сценарии «Вернули к пределу», «Стопа руками
  нет», «Цена за стопом риска»; сделки нет — `KeyNotFoundException`; на биржу команда не ходит.
- [x] 3.3 `Trader`: смена предела не трогает стоп руками, причина закрытия «по стопу» для стопа руками (design, решения 3
  и 7). Проверить тестами `TraderWorkerTests`: «Стоп руками» требования «Смена предела потери у открытых сделок» —
  запроса на биржу нет; «Цена прошла стоп до постановки» — причина `Stop`; стоп руками дальше прежнего ставится на Bybit;
  после возврата к «Риску» новый стоп ставится на Bybit; сценарии spec `trade-profit-protection` «Стоп руками дальше
  предела и безубыток», «Безубыток после смены стопа идеи»; прежние тесты смены предела и безубытка зелёные без правок
  ожиданий.
- [x] 3.4 `PreviewLossLimitQuery` без сделок со стопом руками. Проверить тестом `PreviewLossLimitQueryHandlerTests`:
  сценарий «Сделка со стопом руками»; прежние тесты зелёные без правок ожиданий.

## 4. API

- [x] 4.1 `PUT /api/trades/{id}/stop` с телом `{ stop }` и ответом `TradeResponse`, `DELETE /api/trades/{id}/stop`,
  `stopSource` `hand` (design, решение 6). Проверить тестами `TradesControllerTests`: `PUT` — 200, 404, 409; `DELETE` —
  200 со стопом по пределу, 404, 409 у сделки без стопа руками; `stopSource` `hand` в `GET /api/trades/{id}` и в списке;
  в схеме нет `TradeIdeaStopResponse` и `atLimit`.

## 5. Фронтенд

- [x] 5.1 `npm run generate:api`; `setTradeHandStop`, `dropTradeHandStop` в `api/trades.ts`. Проверить: `typecheck`
  зелёный; тестами — 409 отдаёт `{ ok: false, reason }` у обеих.
- [x] 5.2 `StopEditor` (design, решение 9). Проверить тестами `window.test.tsx`: сценарии требования «Защита в окне
  сделки» — «Открытая сделка с планом», «Стоп дальше предела», «Сохранить стоп», «Стоп не меняли», «Идея без стопа»,
  «Биржа отказала», «Сделка не открыта», «Вернуть к риску», «Без стопа руками»; отказ «Вернуть к риску» стоит под полем.
- [x] 5.3 Пометка «руками» в `stopCell` и в окне. Проверить тестами `trades.test.tsx`: сценарий «Пометка в списке»;
  стоп руками в безубытке — «в ноль»; прежние тесты строки зелёные без правок ожиданий.

## 6. Проверка

- [x] 6.1 Полный прогон: тесты бэкенда и фронтенда, `typecheck`, `lint`, `format:check`, `build`. Проверить: числа
  записаны рядом с базой из 1.1, новый SHA-256 `/openapi/v1.json` записан.
- [x] 6.2 Живая проверка окна на dev-стенде без настоящего Bybit и без торгового Worker'а: открытая сделка, стоп дальше
  предела, сохранение, «Вернуть к риску», смена предела в «Риске». Проверить: окно и «Открытые» показывают «руками»,
  предупреждение «Риска» не называет сделку со стопом руками; снимки 1440×900 лежат в `mockups/after/` и сверены с
  макетом.
- [ ] 6.3 С владельцем на его аккаунте, на открытой сделке минимальной суммы: поставить стоп руками дальше предела,
  сменить предел, вернуть к «Риску». Проверить: после каждого шага стоп на Bybit совпадает с окном; результат записан в
  «Открыто после применения».
- [x] 6.4 `openspec validate hand-stop-over-loss-limit --strict`; раздел «Открыто после применения» заполнен или пуст.

## База

Снята 2026-11-30 в облачной сессии на ветке `feat/hand-stop-over-loss-limit` (94ec57a = `main` 8900da9 и предложение),
до правок кода. В контейнере не было .NET и OpenSpec: поставлены `dotnet-sdk-10.0` 10.0.115 (Ubuntu) и
`@fission-ai/openspec` 2.2.0; Docker запущен локально, `postgres:17` взят с `mirror.gcr.io` (Docker Hub отвечал 429),
Ryuk Testcontainers отключён (`TESTCONTAINERS_RYUK_DISABLED=true`).

- `openspec validate hand-stop-over-loss-limit --strict` — **не valid**: два предупреждения «Requirement text is very
  long (>500 characters)» у MODIFIED «Защита в окне сделки» (`idea-trades`, 576 знаков) и «Защитный стоп» (`trade-risk`,
  576). Тексты этих двух требований сокращены без смены смысла (см. «Открыто после применения»), после чего — valid.
  Имена всех шести изменённых требований `trade-risk`, «Защита в окне сделки» и «Стоп идеи сделки и безубыток» совпадают
  с `openspec/specs`; ни один прежний сценарий изменённых требований из дельт не выпал.
- `dotnet build ProfitFox.slnx -c Release`: 0 предупреждений, 0 ошибок.
- `dotnet test ProfitFox.slnx -c Release`: Unit — 1202 из 1202; Integration — 888 из 888.
- `npm test` (после `npm ci`): 45 файлов, 656 тестов, все пройдены; `typecheck`, `lint`, `format:check`, `build` —
  чисто.
- SHA-256 `/openapi/v1.json` (API этой копии, Release, Development, порт 5240, временная база в контейнере на порту
  5435): `1d3afaefff1c71c4e815ec620d1c6e982edaec595934258d5d700eb85af1baea`; `openapi-typescript` из этого ответа даёт
  `schema.d.ts`, равный лежащему в репозитории.

После применения, 2026-11-30 (задача 6.1):

- `openspec validate hand-stop-over-loss-limit --strict` — valid.
- `dotnet build ProfitFox.slnx -c Release`: 0 предупреждений, 0 ошибок.
- `dotnet test ProfitFox.slnx -c Release`: Unit — 1216 из 1216 (+14); Integration — 902 из 902 (+14).
- `npm test`: 45 файлов, 664 теста (+8); `typecheck`, `lint`, `format:check`, `build` — чисто.
- SHA-256 `/openapi/v1.json` (так же: Release, Development, порт 5240):
  `374ff30cf55ff6462d6be435a66dfb273f05e18e700c936752c9af977a92f3b1` (было `1d3afaef…`); тот же хэш даёт сборка Debug,
  из которой пересобран `schema.d.ts` (5.1): 59 строк добавлено, 17 убрано — `SetTradeHandStop`, `DropTradeHandStop`,
  `SetTradeHandStopRequest` вместо `ChangeTradeIdeaStop`, `ChangeTradeIdeaStopRequest`, `TradeIdeaStopResponse`.

## Открыто после применения

Применено 2026-11-30 в облачной сессии (без владельца, без настоящего Bybit и прода).

- **1.2 — не сделана: владельца нет.** Сессия шла без владельца; вопрос, сохранял ли он «Сохранить стоп» у открытых
  сделок на проде и у каких пар, остаётся ему. Пока ответа нет, такие сделки (если есть) ведутся по старому правилу —
  см. proposal.md, «Мои решения».
- **Дельты спецификаций сокращены (1.1).** `openspec validate --strict` (OpenSpec 2.2.0) отклонял тексты требований
  длиннее 500 знаков. «Защита в окне сделки» (`idea-trades`) и «Защитный стоп» (`trade-risk`) переписаны короче без
  смены смысла: в первом перечисление защиты через «;» и «защита не открытой сделки» вместо «защита сделки в любом
  другом состоянии», во втором убрана ссылка «(требование «Стоп идеи сделки»)» у стопа руками. Сценарии не менялись.
- **Порядок «сначала тест».** Тесты каждой задачи написаны до кода; красный прогон — это сборка, которая без кода задачи
  не компилируется (новые `StopSource.Hand`, `SetHandStop`, `DropHandStop`, миграция в списке версий), отдельно не
  снимался.
- **`ChangeIdeaStop` и `ChangeTradeIdeaStopCommand` удалены не в 2.2 и 3.1, а в 4.1.** Чтобы прогон после каждой группы
  был зелёным, старый метод и старая команда жили, пока их звал `PUT /api/trades/{id}/stop` (его тест ждал `atLimit` до
  4.1); `SetTradeHandStopCommand` появился в 3.1 рядом с ними, а удалены они вместе с прежним ответом в 4.1.
- **2.2 — переписанные тесты `TradeIdeaStopTests`** (звали `ChangeIdeaStop` и проверяли перезапись `IdeaStop` окном или
  стоп на пределе): `A_nearer_stop_of_the_idea_is_the_stop_of_the_trade_and_goes_to_the_exchange` →
  `A_nearer_stop_set_by_hand_is_the_stop_of_the_trade_and_goes_to_the_exchange`;
  `A_farther_stop_of_the_idea_within_the_limit_stands` → `A_farther_stop_set_by_hand_within_the_limit_stands`;
  `A_stop_of_the_idea_beyond_the_limit_stands_at_the_limit_and_is_kept` →
  `A_stop_set_by_hand_beyond_the_limit_stands_as_typed_and_the_limit_is_kept` (клик `100`, предел 3 %, стоп `95`, как в
  спеке); `A_stop_of_the_idea_on_the_side_of_the_profit_from_the_click_stands_as_it_is` →
  `A_stop_set_by_hand_on_the_side_of_the_profit_from_the_click_stands_as_it_is`;
  `The_stop_of_the_idea_of_a_short_is_above_the_price_of_the_click` → `A_stop_set_by_hand_of_a_short_stands_as_typed`;
  `Without_a_limit_the_stop_is_the_stop_of_the_idea_on_the_step_of_the_price` →
  `A_stop_set_by_hand_is_on_the_step_of_the_price`; `The_same_stop_of_the_idea_changes_nothing` →
  `The_same_stop_set_by_hand_changes_nothing`; `The_stop_of_the_idea_changes_only_while_the_trade_is_open` →
  `A_stop_is_set_by_hand_only_while_the_trade_is_open`;
  `The_stop_of_the_idea_of_the_trade_stays_with_it_when_the_limit_changes` и
  `A_wider_limit_takes_the_stop_to_the_price_the_owner_typed` перенесены в `TradeRecountTests` как
  `A_stop_set_by_hand_stays_with_the_trade_when_the_limit_changes` и
  `A_stop_set_by_hand_beyond_the_limit_stands_before_and_after_a_wider_limit` (2.3). У
  `A_new_stop_forgets_the_last_refusal_of_the_exchange`, `A_stop_nearer_than_the_breakeven_is_the_one_in_force`,
  `A_stop_farther_than_the_breakeven_leaves_the_breakeven_in_force`,
  `For_a_short_the_lower_of_the_stop_and_the_breakeven_is_in_force` сменился только вызов (`SetHandStop` вместо
  `ChangeIdeaStop`), ожидания прежние; первому из безубыточных добавлена проверка источника `Hand`.
- **2.2 — стоп руками по цене прежнего стопа**
  (`The_price_of_the_stop_of_the_idea_set_by_hand_makes_the_stop_one_by_hand`): по решению 2 смена одного источника —
  тоже изменение, сделка получает `StopMoved` и Worker ставит ту же цену ещё раз.
- **2.5 — переписан
  `TradeRepositoryTests.The_stop_of_the_idea_the_owner_set_the_refusal_the_new_plan_and_the_mark_to_cancel_read_back`**
  → `The_stop_set_by_hand_the_refusal_the_new_plan_and_the_mark_to_cancel_read_back`: ожидание было «`IdeaStop` 228,
  стоп 230.28 по пределу», стало «`IdeaStop` 231.38, стоп 228 руками, `LossLimit` 3». Список версий в
  `MigrationTests.After_the_start_the_strategy_tables_are_there_and_the_database_has_every_migration` получил
  `202611300001` (по устройству, не по ожиданиям). Ограничение — `trades_stop_source_check` (имя Postgres по умолчанию,
  проверено в `pg_constraint`).
- **3.1 — `ChangeTradeIdeaStopTests` переименован в `SetTradeHandStopTests`.** Переписаны (ожидание было «стоп идеи» или
  «на пределе», стало «руками»):
  `A_nearer_stop_of_the_idea_is_the_stop_of_the_trade_marked_to_send_and_nothing_goes_to_Bybit` →
  `A_nearer_stop_set_by_hand_is_the_stop_of_the_trade_marked_to_send_and_nothing_goes_to_Bybit`;
  `A_stop_of_the_idea_beyond_the_limit_stands_at_the_limit_and_the_answer_says_so` →
  `A_stop_set_by_hand_beyond_the_limit_stands_as_typed`; `The_idea_and_its_stop_do_not_change` →
  `The_idea_its_other_trade_and_the_stop_of_the_idea_at_the_click_do_not_change` (вторая сделка по идее — на втором
  аккаунте, записана через `TradeBench.Hold`);
  `Without_a_limit_a_stop_half_the_way_to_the_liquidation_is_refused_and_a_nearer_one_stands` (источник `Idea` →
  `Hand`); `The_same_stop_of_the_idea_is_taken_and_writes_nothing` →
  `The_same_stop_set_by_hand_is_taken_and_writes_nothing`. У
  `A_stop_of_a_long_at_or_above_the_price_is_refused_and_nothing_changes`,
  `Without_the_price_of_the_pair_the_stop_is_refused`,
  `A_trade_waiting_for_its_entry_refuses_and_an_unknown_one_is_not_found` сменилась только команда (плюс проверка, что
  источник прежний). Новый — «Предел есть, стоп у ликвидации» на паре с кликом `100`. Команда возвращает `Trade`, а не
  `TradeIdeaStopChange`.
- **3.2 — тексты отказов «Вернуть к риску»**, которых нет в спеке: «У сделки нет стопа руками.» и (без предела и без
  стопа идеи) «Предел потери не задан, а у идеи нет стопа: стоп вернуть не к чему.»; «Стоп по «Риску» 97 уже за ценой
  96.» — по design, решение 4. Проверка цены идёт под замком сделки: `DropHandStop` считается на прочитанной сделке, и
  при отказе ничего не пишется. Общие для двух команд отказ «не открыта», цена и шаг цены вынесены в `TradeStops` (папка
  `SetTradeHandStop`).
- **3.3 — `TraderWorkerTests.IdeaStop.cs`.** Переписаны по источнику:
  `A_farther_stop_of_the_idea_goes_to_Bybit_though_the_stop_there_is_nearer` →
  `A_farther_stop_set_by_hand_goes_to_Bybit_though_the_stop_there_is_nearer` (`Idea` → `Hand`);
  `A_stop_of_the_idea_the_price_passed_before_the_send_closes_the_trade_by_the_stop` →
  `A_stop_set_by_hand_the_price_passed_before_the_send_closes_the_trade_by_the_stop` (причина та же — `Stop`; без правки
  `Trader` он падает, проверено). У `A_stop_set_while_the_Worker_does_not_run_waits_marked_and_goes_once_it_runs`,
  `A_refusal_of_Bybit_is_kept_with_its_reason_the_stop_there_stays_and_it_is_tried_again`,
  `The_stop_of_the_idea_taken_away_on_Bybit_is_put_back`,
  `A_trade_that_closes_before_the_send_does_not_send_the_new_stop`,
  `A_stop_of_the_idea_nearer_than_the_breakeven_goes_to_Bybit_and_is_in_force`,
  `A_stop_of_the_idea_farther_than_the_breakeven_is_kept_and_nothing_goes`,
  `The_breakeven_moves_after_the_stop_of_the_idea_changed` сменилась только команда, ожидания прежние.
  `TraderWorkerTests.LossLimit.cs` и тесты безубытка не правились.
- **3.4 — кода нет**: `PreviewLossLimitQuery` пропускает сделку со стопом руками через `StopBy` (2.3), как и задумано в
  решении 3; тест `A_trade_with_a_stop_set_by_hand_is_not_told` поэтому без 2.3 падает, а без правки запроса — нет.
- **4.1 — переписан `TradesControllerTests.Changing_the_stop_of_the_idea_answers_the_trade_and_the_limit_409_and_404`**
  → `Setting_the_stop_by_hand_answers_the_trade_409_and_404`: ответ был `{ trade, atLimit: true }` со стопом `230.28`
  «limit» и `ideaStop` `228`, стал `TradeResponse` со стопом `228` «hand» и `ideaStop` `231.38`. Новый тест «Вернуть к
  риску» берёт идею со стопом `225` (дальше предела 3 % — `230.28`), чтобы возврат дал стоп по пределу, как в задаче; у
  идеи стенда со стопом `231.38` возврат даёт стоп идеи. Тест схемы читает `/openapi/v1.json` так же, как
  `AccountsControllerTests`. `TradeIdeaStopChange`, `TradeIdeaStopResponse`, `ChangeTradeIdeaStopRequest`,
  `ChangeTradeIdeaStopCommand` и `Trade.ChangeIdeaStop` удалены.
- **5.1.** `schema.d.ts` пересобран `npm run generate:api` из `/openapi/v1.json` API этой копии (Debug, порт 5240) и
  отформатирован Prettier. В `api/trades.test.ts` переписаны `changes the stop of the idea and gives the trade with
  atLimit` → `sets the stop by hand and gives the trade` (тело `{ stop }`, ответ — сделка) и `gives the refusal of the
  stop on 409` → `gives the refusal of the stop by hand on 409`; добавлены два теста `dropTradeHandStop`.
- **5.2 — переписанные тесты `window.test.tsx`:** `tells a saved stop beyond the limit as going to Bybit, not as a
  warning` → `tells a saved stop by hand beyond the limit as «руками» going to Bybit, its price in the field`; `warns
  before saving that a stop farther than the limit stands at the limit` → `does not write about the limit for a stop
  beyond it and shows it «руками» once saved`; `does not warn about a stop nearer than the limit, and warns the other
  way for a short` → `does not write about the limit for a short either`; `saves the stop, stays open and says the stop
  is being set at Bybit` (тело `{ stop: 233 }`, «233.00 · руками» вместо «стоп идеи»); `leaves the field empty for an
  idea without a stop and takes the price typed as its stop` (тело `{ stop: 232 }`, ответ — сделка). В `shows the
  protection as text without the buttons for a trade not open` добавлена проверка, что «Вернуть к риску» нет; ожидания
  прежние.
- **5.2 — окно и макет.** «Стоп сделки» у открытой сделки рисует теперь `StopEditor` (строка с источником и кнопкой
  «Вернуть к риску» справа, как на макете 24), у неоткрытой — прежний текст. Подсказку макета под полем «стоп руками:
  предел 3 % (230.28) его не режет и не пересчитывает» не делал: сценарий «Стоп дальше предела» требует, чтобы окно не
  писало о пределе, а решение 9 подсказки не называет. Отказ «Вернуть к риску» — текст сервера как есть, без хвоста
  макета «стоп руками остаётся». «на Bybit пока стоит 231.38» в строке состояния по-прежнему нет: цену стопа на бирже
  API не отдаёт. `limitStop` окно больше не читает (решение 6).
- **5.3.** Пометка «руками» — `text-warn`, как «по пределу N %»; при безубытке — только «в ноль». Прежние тесты строки
  не правились.
- **6.2 — сделана на стенде этой копии, без настоящего Bybit и без торгового Worker'а.** API (Release, Development, порт
  5240, временная база в контейнере на порту 5435) читал цены и правила пар не с Bybit — он из контейнера недоступен, —
  а с локальной заглушки двух публичных методов Bybit V5 (`/v5/market/tickers`, `/v5/market/instruments-info`), заданной
  через `Bybit:RestAddress`; заглушка в репозиторий не входит. В базу вручную записаны аккаунт без ключей, «Риск» с
  пределом 3 % и две открытые сделки: лонг `SOLUSDT` (клик `237.40`, стоп идеи `231.38`, цена `238.10`) и шорт `XRPUSDT`
  (стоп `1.4549` по пределу 3 %). Vite на 5173, сценарий — Playwright. Проверено: ввод `228.00` — под полем пусто, слова
  «предел» в блоке нет; после «Сохранить стоп» — «Стоп сделки 228.00 · руками», кнопка «Вернуть к риску», «ставится на
  бирже», в поле `228`; строка «Открытых» — `228.00` «руками»; «Риск», предел `2` без сохранения — «Стоп сменится:
  XRPUSDT 1.4549 → 1.4408», `SOLUSDT` нет; цена `230` — отказ «Стоп по «Риску» 231.38 уже за ценой 230.» под полем, стоп
  руками остался; цена `238.10` — «Вернуть к риску» даёт «231.38 · стоп идеи», в поле `231.38`, кнопки нет. Снимки
  1440×900 — `mockups/after/24-*.png`, сверены с макетом 24 (отличия — см. 5.2). Без Worker'а «ставится на бирже» не
  уходит, и «Сейчас» пусто: это ожидаемо.
- **6.3 — не сделана: владельца и его аккаунта нет.** Проверка на настоящем Bybit (стоп руками дальше предела, смена
  предела, возврат к «Риску» — стоп на бирже совпадает с окном) остаётся владельцу. До неё путь на биржу проверен только
  против `FakeBybit` в `TraderWorkerTests`.
