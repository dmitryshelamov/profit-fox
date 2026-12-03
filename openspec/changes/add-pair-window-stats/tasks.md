# Tasks

В каждой группе тесты пишутся первыми и падают, пока нет кода группы. Имена сценариев взяты из
`specs/pair-windows/spec.md`, решения — из `design.md`. Вид таблицы — по `mockups/32-pair-windows.png`, это снимок
доски Penpot `32 Пара · окна`.

## 1. Окна в книге рынка

- [x] 1.1 Тип окна `PairWindow` в `backend/src/ProfitFox.Domain/ValueObjects/Market` с XML-описанием полей
  (design.md, решение 5): `Hours`, `Change`, `Turnover`, `Volume`, `BuyVolume`, `OpenInterestChange`, `FundingSum`,
  все значения `decimal?`. В `MarketPair` — поле `Windows` (по умолчанию пустой список). Проверка: решение собирается,
  все тесты, что создают `MarketPair`, зелёные без правок.
- [x] 1.2 Тесты в `backend/tests/ProfitFox.Tests.Unit/Application/Services/Market/MarketBookTests.cs` на настоящем
  `MarketBook`. Проверка: тесты собираются и падают без окон. Сценарии:
  - «Окна снимка пары»: «Окно 4 часа», «Окна сдвигаются»;
  - «Изменение цены в окне»: все три;
  - «Оборот и объём окна»: все три;
  - «Доля покупок в окне»: сумма объёма покупателей и пустота при неизвестной минуте;
  - «Изменение OI в окне»: все три;
  - «Выплаты фандинга в окне»: все три;
  - «Окна акции»: «Окно через ночь».
  Плюс: у снимка `Change1h`, `Change4h`, `Change24h` и `Turnover24h` равны значениям окон 1, 4 и 24 часа; у акции
  `OpenInterestChange` и `FundingSum` пусты.
- [x] 1.3 Общая функция окна в `MarketBook.Snapshot` (решения 1–4): изменение, оборот, объём и объём покупателей по
  границам решения 2. OI — через новый `Pair.InterestAtOrBefore` и первую точку в пределах 15 минут. Выплаты — в
  `(начало, конец]`. Поля `Change1h`, `Change4h`, `Change24h`, `Turnover24h` берутся из окон. `InterestBefore` не
  меняется. Проверка: тесты 1.2 зелёные, остальные тесты `MarketBookTests` и `IdeaScanner*Tests` не меняются и
  зелёные.

## 2. Хранение окон в снимке

- [x] 2.1 Миграция `market_pairs.windows jsonb NULL` следующим свободным номером в
  `ProfitFox.Infrastructure/Persistence/Postgres/FluentMigrator/Migrations` (решение 5); `Down` удаляет колонку.
  Проверка: интеграционные тесты поднимают базу с миграцией без ошибок.
- [x] 2.2 Тесты в `backend/tests/ProfitFox.Tests.Integration/.../Market/MarketPairRepositoryTests.cs`. Проверка: тесты
  падают без записи окон. Что проверяют:
  - `ReplaceAsync` → `FindAsync` возвращает семь окон с теми же значениями, пустые — пустыми;
  - пара без окон (снимок со старым кодом) читается с пустым списком;
  - `ListAsync` работает как раньше.
- [x] 2.3 `MarketPairRepositoryQueries` и `MarketPairRepository` (решение 5): массив `text[]` окон в `unnest` с
  приведением к `jsonb`, чтение колонки только в `FindAsync`. Проверка: тесты 2.2 зелёные. Тест `ReplaceAsync` на 1000
  пар с окнами проходит; время записи — в заметках сессии рядом со временем без окон.

## 3. API пары

- [ ] 3.1 Тесты API одной пары в `backend/tests/ProfitFox.Tests.Integration/Presentation/Controllers` (рядом с
  `MarketShareApiTests.cs`). Проверка: тесты падают без поля. Сценарии требования «Окна в ответе пары»: «Окна пары» и
  «Список без окон». Плюс: `buyShare` — частное сумм, `null` при нулевом объёме; у акции `openInterestChange` и
  `fundingSum` — `null`.
- [ ] 3.2 `PairWindowResponse` и поле `Windows` в `MarketPairResponse`, конвертер в `MarketResponses` (заполняется только
  для одной пары), `GetMarketPairQueryHandler` (решение 6). Проверка: тесты 3.1 зелёные; `schema.d.ts` пересобран
  против API этой ветки и получил только добавления.

## 4. Таблица на странице пары

- [ ] 4.1 Тесты в `frontend/src/pages/market/pair.test.tsx` и `sharePage.test.tsx`. Проверка: тесты падают без таблицы.
  Сценарии требований «Таблица окон на странице пары» (все три) и «Окна акции» — «Строки акции». Плюс: тон доли
  покупок выше и ниже 50 %; подпись «Объём, SOL» у `SOLUSDT`; при `windows: null` таблицы нет.
- [ ] 4.2 Компонент `PairWindows` в `PairPage.tsx` под шапкой и нужные хелперы `format.ts` с тестами в `format.test.ts`
  (решение 7). Цвета берутся из токенов темы, hex в странице нет. Проверка: тесты 4.1 и `format.test.ts` зелёные;
  `npm run lint`, `npm run typecheck`, `npm run build` проходят.

## 5. Макет в change

- [x] 5.1 Снимок доски Penpot `32 Пара · окна` лежит в `mockups/32-pair-windows.png`. Проверка: файл открывается, на нём
  таблица под шапкой `SOLUSDT`.

## 6. Проверка целиком

- [ ] 6.1 Отдельный дев: временная база, API и Worker этой ветки, живая лента сервиса данных. Общую базу разработки не
  трогать. Через 2–3 минуты после старта Worker на странице `BTCUSDT`:
  - таблица заполнена;
  - «24 ч» в строках «Цена» и «Оборот» совпадает с шапкой;
  - «Фандинг, выплаты» в окне «1 ч» — `0` или сумма выплат этого часа;
  - строки акции `SBER` — без OI и фандинга.
  В заметках сессии записать шаг точек OI в книге и единицы объёма акции (design.md, риски). Снимок экрана сверить с
  `mockups/32-pair-windows.png`.
- [ ] 6.2 Весь бэкенд (`dotnet test`) и фронт (`npm test`) зелёные; `openspec validate add-pair-window-stats --strict`
  проходит.
- [ ] 6.3 (владелец) На проде после выкатки: таблица видна на странице пары и меняется раз в минуту.

## Workflow follow-up

- Коммит, пуш и PR — только по слову владельца.
- Архивировать change после проверки 6.3 владельцем.
