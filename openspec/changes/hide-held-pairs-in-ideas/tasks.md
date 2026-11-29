# Tasks

## 1. API: выбор `hideHeld`

- [x] 1.1 Тесты первыми в `backend/tests/ProfitFox.Tests.Integration/Presentation/Controllers/IdeasApiTests.cs` и
  `IdeaStrategiesTests.cs` (сделки заводить как в `TradesControllerTests.cs`): сценарии spec strategy-ideas «Скрыть пары
  в сделке» — «Все идеи пары в сделке», «Без выбора», «Сделка на другом аккаунте», «Сделка ждёт входа или в ошибке»,
  «Закрытая сделка», «Числа по стратегиям». Проверка: тесты падают до 1.2.
- [x] 1.2 `HideHeld` в `IdeaListQuery`, `GetIdeasQuery`, `GetIdeaStrategiesQuery` и их обработчиках; параметр
  `[FromQuery] bool? hideHeld` с XML-описанием в `IdeasController` у списка и у `strategies`; в
  `IdeaRepository.Where` условие `NOT EXISTS (… trades t WHERE t.symbol = i.symbol AND t.state IN {TradeRows.Holding})`
  (design.md, решения 1–3). Проверка: тесты 1.1 зелёные, `dotnet build` без предупреждений, `dotnet format
  --verify-no-changes` чистый.

## 2. Фронтенд: галочка «Скрыть пары в сделке»

- [x] 2.1 Пересобрать `frontend/src/api/generated/schema.d.ts` из OpenAPI (тем же скриптом, что прежде); `hideHeld` в
  `IdeaChoices` (`api/ideas.ts`) с комментарием. Проверка: `npm run typecheck` (или `tsc`) проходит.
- [x] 2.2 Тесты первыми в `frontend/src/pages/ideas/ideas.test.tsx` по образцу «Только со стопом», сценарии spec
  strategy-ideas «Галочка „Скрыть пары в сделке“»: галочка во вкладке
  «Открытые» отправляет `hideHeld=true` и показывает первую страницу; снятая — параметра нет; значение помнится
  (`storedIdeaChoices` берёт `hideHeld`); в «Журнале» и в таблице страницы пары галочки нет. Проверка: тесты падают до
  2.3.
- [x] 2.3 `Check` «Скрыть пары в сделке» в `IdeaChoiceRow` рядом с «Только со стопом» (только `kind === 'open'`),
  `hideHeld` в `flagChoices`; обновить комментарий `IdeaChoiceRow`. Проверка: тесты 2.2 зелёные, `npm test`, `npm run
  lint` и сборка фронта проходят.

## 3. Проверка целиком

- [x] 3.1 Весь бэкенд (`dotnet test`) и фронт (`npm test`) зелёные; `openspec validate hide-held-pairs-in-ideas
  --strict` проходит.
- [ ] 3.2 (владелец) На деве или проде: войти в идею, поставить галочку — все идеи этой пары пропали, ряд стратегий
  уменьшился; снять — вернулись.

## Workflow follow-up

- Ревью в основной сессии, PR в `main`, архив изменения — после согласия владельца.

## Заметки сессии реализации

- 1.1: сделки тестов пишутся через `ITradeRepository.OpenAsync`, а их состояние ставится в `trades` (`TradeBench.Hold`),
  как ставит состояния `RiskControllerTests`: вход через API даёт только «Ждёт входа» и требует поддельного Bybit на
  хосте `IdeasApiTests`.
- 1.2: `dotnet format --verify-no-changes` не чист на этой ветке и до изменения: те же 913 ошибок (894 FINALNEWLINE —
  файлы кончаются переводом строки, а `.editorconfig` велит `insert_final_newline = false`, — 13 WHITESPACE, 6 IMPORTS,
  среди них `IdeaRepository.cs`) с изменением и без него; изменение новых не добавляет. Чужие файлы не тронуты.
- 1.2: условие применяется только к открытым идеям (`Kind == Open`), и контроллер передаёт `hideHeld` только списку и
  `strategies`, не сводке и не итогам по баллу (design.md, решение 4).
