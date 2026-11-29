# Tasks

Тесты бэкенда запускаются из `backend/`: `dotnet test ProfitFox.slnx`; фронтенда — из `frontend/`: `npm test`, `npm run
typecheck`, `npm run lint`, `npm run format:check`, `npm run build`. Каждая задача начинается с теста, который без неё
падает, и каждая группа заканчивается зелёным прогоном всех тестов своей части.

Порядок групп — порядок работы. Слои и папки — по README, «Слои». Настоящий Т-Инвест участвует только в задаче 7.2, при
владельце и только чтением: ни одной заявки это изменение не отправляет. Токен и мастер-ключ не попадают ни в
репозиторий, ни в журнал, ни в вывод задач.

Ожидания прежних тестов аккаунтов и сделок Bybit не правятся, кроме формы `AccountResponse` (новые поля,
необязательные `uid` и `apiKey`). Если задача требует иного — остановиться и записать это в «Открыто после применения».

## 1. База

- [x] 1.1 Снять базу до правок: сборка Release, тесты бэкенда и фронтенда, SHA-256 `/openapi/v1.json` и
  `Fixtures/EngineVersions.json`. Проверить: числа и хэши записаны в разделе «База» этого файла.
- [ ] 1.2 Подключить пакет `Tinkoff.InvestApi` 0.6.25 в `Directory.Packages.props` и в
  `ProfitFox.Infrastructure.csproj`; перенести из `profit-fox-market-data` файл `russian_trusted_root_ca.cer` в
  `Infrastructure/Clients/TInvest/Certificates` с копированием в выходной каталог. Проверить: сборка Release без
  предупреждений; файл есть в `bin` API и Worker'а и в образах (`docker build` обоих Dockerfile).

  Пакет подключён, файла нет (см. «Открыто после применения»). Без файла уже проверено, без `dotnet publish` и без
  сети (третий круг): `TInvestRootOutputTests` копирует во временную папку только файлы проектов с пустышкой
  `Fixtures/TInvest/dummy-root.cer` в папке корня и спрашивает у MSBuild, что копируют API и Worker, — цели
  `GetCopyToOutputDirectoryItems` и `GetCopyToPublishDirectoryItems` отдают файл обоим через ссылку на проект
  Infrastructure, с `CopyToOutputDirectory` и `CopyToPublishDirectory` = `PreserveNewest` и путём
  `Clients/TInvest/Certificates/…`, который читает `TInvestCertificates.RootFile`; без элемента в `.csproj` файл никуда
  не копируется (тест на это есть). Второй, дешёвый тест сверяет каждый `*.cer` исходной папки корня с `bin` API,
  Worker'а и самих тестов байт в байт — пока файла нет, сверять ему нечего. `.dockerignore` (отбрасывает только `bin`,
  `obj` и прочее не из `src`) и оба Dockerfile (`COPY backend/`, `dotnet publish`, `COPY --from=build /app .`) файл не
  отбрасывают, но сами образы тесты не собирают: **настоящий файл внутри обоих образов после `docker build` проверяет
  владелец — шаг 4 ниже.**

  **Владельцу — с настоящим файлом:**
  1. Взять корень «Russian Trusted Root CA» Минцифры — тот же `russian_trusted_root_ca.cer`, что в
     `profit-fox-market-data`, или с официальной страницы Минцифры/Госуслуг; сверить его отпечаток SHA-256 с
     опубликованным там. Формат — DER или PEM: читаются оба.
  2. Положить его ровно в `backend/src/ProfitFox.Infrastructure/Clients/TInvest/Certificates/russian_trusted_root_ca.cer`
     (имя и папка — те, что читает стенд) и закоммитить вместе с отметкой этой задачи.
  3. `dotnet build backend/ProfitFox.slnx --configuration Release`: файл есть в
     `src/ProfitFox.Presentation/bin/Release/net10.0/Clients/TInvest/Certificates/` и в том же месте у
     `src/ProfitFox.Worker`.
  4. `docker build` обоих Dockerfile из корня репозитория: файл есть в `/app/Clients/TInvest/Certificates/` обоих образов
     (`docker run --rm --entrypoint ls <образ> /app/Clients/TInvest/Certificates`).
  5. Запустить API и Worker: в журнале нет предупреждения «The root certificate of T-Invest … is absent». Если файл не
     читается, API не стартует и называет файл, а Worker стартует с одной ошибкой «The root certificate of T-Invest …
     does not read» — значит, положен не тот файл.
  6. Отметить 1.2 и записать отпечаток в «Итог»; затем — задача 7.2.

## 2. Домен и хранение

- [x] 2.1 Перечисление `Exchange` (`Bybit`, `TInvest`; если `add-moex-shares` уже применено — его же) и новые поля
  `ExchangeAccount` (`Exchange`, `BrokerAccount`, `BrokerAccountName`, `Tariff`;
  необязательные `Uid`, `ApiKey`). Проверить: тесты сущности и прежние тесты аккаунтов зелёные.
- [x] 2.2 `TInvestAccountRules.Check` в `Domain/Services/Accounts`: счёт открыт, брокерский, доступ полный; порядок
  проверок и тексты причин. Проверить тестами `TInvestAccountRulesTests`: сценарии spec «Два счёта», «Токен только для
  чтения» и закрытый счёт.
- [x] 2.3 Миграция `exchange_accounts`: `exchange` с умолчанием `bybit` и проверкой значений, `broker_account`,
  `broker_account_name`, `tariff`, необязательные `uid` и `api_key`, проверка строки по бирже, уникальный индекс
  `broker_account`. Проверить интеграционным тестом миграции: прежняя строка читается как `bybit`; строка `tinvest` без
  `broker_account` и строка `bybit` без `uid` отклонены базой.
- [x] 2.4 `ExchangeAccountRepository`: запись и чтение новых полей; `AddAsync` различает занятое имя, UID и счёт
  брокера; запоминание маржинальной торговли и тарифа. Проверить тестами репозитория: сценарии «Тот же счёт другим
  токеном», «Два счёта одного токена», «Тот же счёт после удаления», «Имя занято аккаунтом другой биржи».

## 3. Порт и адаптер Т-Инвест

- [x] 3.1 Порт `ITInvestAccountReader` в `Application/Ports/Exchange` и его значения (счёт токена, маржинальная
  торговля, свободные рубли). Проверить: сборка; порт не ссылается на типы пакета Т-Инвест.
- [x] 3.2 `TInvestCertificates` и `TInvestRegistrar`: канал gRPC к `TInvest:Endpoint` с
  `ThrowOperationCanceledOnCancellation`; правило адреса и доверие сертификату по design.md, решение 5; настройки
  `TInvest:Endpoint`, `TInvest:AppName`, `TInvest:CallTimeout` с проверкой при старте. Проверить тестами: сценарии
  «Чужой адрес в настройках», «Заглушка на стенде разработки»; адрес этой машины в production отклонён; `http` отклонён;
  цепочка к корню из файла принята, цепочка к системному корню принята, самоподписанная — нет (образец —
  `TInvestCertificatesTests` market-data).
- [x] 3.3 `FakeTInvest` в интеграционных тестах: сервер gRPC в процессе, отвечающий `GetAccounts`, `GetInfo`,
  `GetMarginAttributes`, `GetPositions` заданными ответами и статусами и записывающий заголовки вызовов. Проверить:
  тест поднимает его и получает заданный ответ сгенерированным клиентом.
- [x] 3.4 `TInvestAccountClient`: четыре чтения, заголовки `authorization` и `x-app-name`, дедлайн вызова, разбор
  статусов по design.md, решение 5. Проверить на `FakeTInvest`: счета с тремя уровнями доступа; `UNAUTHENTICATED` и
  `PERMISSION_DENIED` → `ExchangeKeyRejectedException` (сценарий «Доступ запрещён»); `UNAVAILABLE`, `INTERNAL`,
  `ABORTED`, `DEADLINE_EXCEEDED`, `RESOURCE_EXHAUSTED` и молчание дольше дедлайна → `ExchangeUnavailableException`
  (сценарий «Т-Инвест молчит»); отменённый стендом вызов — `OperationCanceledException`, а не отказ; маржинальные
  показатели → `Enabled`, код `30051` → `Disabled`, иной отказ → `Unknown`; свободные рубли — `money − blocked`;
  `limits_loading_in_progress` → «идёт пересчёт»; ни токена, ни текста трейлеров нет ни в одном сообщении журнала
  теста.

## 4. Команды и API

- [x] 4.1 `GetTInvestBrokerAccountsQuery` и `POST api/accounts/tinvest/brokers`. Проверить тестами обработчика и
  контроллера: сценарии «Два счёта», «Токен не принят», «Т-Инвест недоступен»; токена нет в ответе.
- [x] 4.2 `AddTInvestAccountCommand` и `POST api/accounts/tinvest`: порядок проверок по design.md, решение 3; момент
  добавления до микросекунды. Проверить: сценарии «Аккаунт добавлен», «Пустой токен», «Счёта у токена нет», «Доступ
  забрали между шагами», «Т-Инвест недоступен», «Маржинальная включена», «Маржинальная выключена», «Ответ непонятен»,
  «Т-Инвест не ответил при добавлении», «Токен в базе», «Токен в журнале»; тест с часами точнее микросекунды.
- [x] 4.3 `GetAccountBalanceQuery` по бирже аккаунта; `AccountBalanceResponse` с `currency`, `tariff`, `tradable`.
  Проверить: сценарии «Рубли показаны», «Тариф рядом», «Идёт пересчёт лимитов», «Токен отозван», «Доступ стал только
  чтением», «Включили у брокера»; сценарии баланса Bybit прежние.
- [x] 4.4 `AccountResponse` с биржей и счётом брокера; список, переименование и удаление для аккаунта Т-Инвест.
  Проверить: сценарии «Аккаунт Т-Инвест в списке», «Токена в ответе нет», «Прежние аккаунты», «Переименование биржу не
  меняет»; `/openapi/v1.json` пересобран, `schema.d.ts` обновлён.

## 5. Аккаунт на своей бирже

- [x] 5.1 Параметр `exchange` у списка аккаунтов; расчёт входа и вход отклоняют аккаунт не `bybit` до обращения к
  бирже; `SaveTradeSettingsCommand` отклоняет аккаунт по умолчанию не `bybit`. Проверить: сценарии «Идея Bybit и аккаунт
  Т-Инвест», «В диалоге только свои»; тест сохранения настроек риска с аккаунтом Т-Инвест.
- [x] 5.2 Торговый Worker не открывает поток Bybit и не опрашивает Bybit по аккаунту `tinvest`. Проверить тестом
  `Trader` на подставной бирже: аккаунт `tinvest` со строкой сделки, записанной в обход API, не даёт ни одного вызова
  Bybit и пишет предупреждение.

## 6. Фронтенд

- [x] 6.1 `AccountsPage`: колонка «Биржа», строка аккаунта Т-Инвест, рубли по «Показать». Проверить тестами
  `accounts.test.tsx`: сценарии «Строка аккаунта Т-Инвест», «Рубли в строке»; прежние сценарии раздела зелёные.
- [x] 6.2 Диалог: выбор биржи, шаг «Найти счета», выбор счёта, отказ сервера. Проверить: сценарии «Выбор счёта», «Один
  годный счёт», «Токен изменили после поиска», «Отказ в диалоге Т-Инвест».
- [x] 6.3 Диалог входа и «Риск» берут аккаунты своей биржи; подсказка кнопки «Войти», когда аккаунтов Bybit нет.
  Проверить: сценарий «Только аккаунт Т-Инвест»; тесты `entry.test.tsx` и `risk.test.tsx` зелёные.

## 7. Проверка

- [x] 7.1 Полный прогон: сборка Release без предупреждений, тесты бэкенда и фронтенда, typecheck, lint, format,
  `openspec validate add-tinvest-accounts --strict`; `Fixtures/EngineVersions.json` не изменился. Проверить: числа
  записаны в «Итог».
- [ ] 7.2 С владельцем, на dev-стенде с одноразовой базой, только чтение: владелец сам вводит токен своего счёта;
  записать — статус и число отказа на неверный токен (`UNAUTHENTICATED` или `PERMISSION_DENIED`); что лежит в
  `Status.Detail` на неверный токен — число брокера, текст или пусто (стенд любой такой ответ считает отказом токена, от
  `Detail` зависит только код в причине; а вот ответ шлюза голым HTTP 401 без gRPC стенд примет за «не отвечает» — тогда
  править адаптер);
  уровни доступа счетов токена; ответ `GetMarginAttributes` его счёта (показатели или код отказа); `GetPositions`:
  есть ли рублёвая строка и её вид, входит ли `blocked` в `money` (сравнить с приложением брокера при выставленной
  руками заявке или записать «не проверено»), единицы `securities.balance` и `blocked` — штуки или лоты; название
  тарифа; какие заголовки и трейлеры `x-ratelimit-*` приходят; действует ли ещё сертификат «Russian Trusted Sub CA» и
  кто издатель. Проверить: ответы записаны в «Итог» без токена, номера счёта и сумм; адаптер и design.md, решение 5,
  приведены к ним.
- [x] 7.3 Вручную на dev-стенде: добавить аккаунт Т-Инвест, «Показать», переименовать, удалить; открыть диалог входа по
  идее Bybit. Проверить: снимки экрана раздела и диалога в `screens/`, аккаунта Т-Инвест в диалоге входа нет.

## База

Снята в облачной сессии 2026-11-29 на `da662d8` (ветка `apply/add-tinvest-accounts` от
`docs/propose-tinvest-integration`), до правок кода. .NET SDK 10.0.115 (пакет Ubuntu `dotnet-sdk-10.0`), Node 22.23.5,
Postgres 17 в Docker (Testcontainers), OpenSpec CLI 2.2.0.

- Сборка `dotnet build ProfitFox.slnx --configuration Release`: 0 предупреждений, 0 ошибок.
- Тесты бэкенда: unit 1149, интеграционные 797, все зелёные.
- Тесты фронтенда: 582 в 43 файлах, все зелёные; typecheck, lint, format, build — чисто.
- SHA-256 `Tests.Integration/Fixtures/EngineVersions.json`:
  `8531a12c149c44158e22d664c7feb4c7592ada433df3a5981c6274b8d72f8fe2`.
- SHA-256 `/openapi/v1.json` (API этой ветки в `Development` на `http://localhost:5299`, своя база в Docker на
  `127.0.0.1:5436`, адреса сервиса данных — `localhost`, которому никто не отвечает):
  `06e5d19363f8ebb6f2a0f53826de161c314a36f44965d7fbfa4c51b3acaf7530`; `openapi-typescript` по нему даёт
  `frontend/src/api/generated/schema.d.ts` без изменений (SHA-256
  `1552c87631971188e22b9167256ee42bb56c75a435b4880dba62ec8b077b9ce6`).

## Итог

Снят в облачной сессии 2026-11-29 на ветке `apply/add-tinvest-accounts`, после групп 1–6.

- Сборка `dotnet build ProfitFox.slnx --configuration Release --no-incremental`: 0 предупреждений, 0 ошибок; проверка
  однострочных `<summary>` из CI — чисто.
- Тесты бэкенда: unit 1187 (база 1149, +38), интеграционные 878 (база 797, +81), все зелёные.
- Тесты фронтенда: 594 в 43 файлах (база 582, +12), все зелёные; typecheck, lint, format, build — чисто.
- `openspec validate add-tinvest-accounts --strict` — валидно.
- `Fixtures/EngineVersions.json` не изменился (SHA-256 `8531a12c…f8fe2`, как в «Базе»).
- `/openapi/v1.json` после изменения (тот же способ, что в «Базе»): SHA-256
  `f9f82c3ad5313bced250361589773eb594ee8be152d217c72d120fde4db46001`; `schema.d.ts` пересобран по нему
  `openapi-typescript`, SHA-256 `5b8a7e2934e81e1d2645fadecf32b68542f294bb246733a16a2484f9edc04264`.
- Задача 7.3 — на стенде в облачной сессии, не у владельца: своя база в Docker, API в Development с
  `TInvest:Endpoint` = `FakeTInvest` этой машины (отдельный процесс из кода тестов; корень его сертификата положен в
  `bin` API под именем файла корня и после проверки удалён), фронтенд — Vite. Аккаунт Bybit и открытая идея `SOLUSDT`
  записаны в базу SQL: Bybit и сервис данных отсюда недоступны. Добавлен аккаунт Т-Инвест «Акции» (ИИС в списке
  недоступен с причиной, брокерский счёт выбран сразу), «Показать» — `150 000.50 ₽` и «полный доступ · trader»,
  переименование в «Брокерский» биржу и счёт не меняет, удаление прошло; в поле «Аккаунт» диалога входа по `SOLUSDT` —
  только «Основной». Расчёт в диалоге отвечает «Bybit не отвечает»: Bybit отсюда недоступен. Токена нет ни в журнале API,
  ни в журнале заглушки. Снимки — `screens/accounts.jpg`, `screens/accounts-dialog-tinvest.jpg`,
  `screens/entry-dialog.jpg`.

## Открыто после применения

Итог применения в облачной сессии 2026-11-29: группы 1–6 и задачи 7.1, 7.3 сделаны, кроме файла корня из 1.2; задача
7.2 — владельца, не начиналась. Числа — в «Итоге».

- **1.2, файл корня — не сделано, задача не отмечена.** `russian_trusted_root_ca.cer` из `profit-fox-market-data` не
  перенесён: доступ к этому репозиторию сессии не дан (подключение отклонено правами), официальные адреса сертификата
  из облака недоступны, а брать корень доверия из чужих копий нельзя. Код готов: корень читается из
  `Infrastructure/Clients/TInvest/Certificates/russian_trusted_root_ca.cer` рядом с приложением, `.csproj` копирует
  `*.cer` этой папки в выходной каталог. Без файла API и Worker стартуют с одним предупреждением, остаётся только
  системное хранилище, и вызовы настоящего Т-Инвест отвечают «Стенд не доверяет сертификату Т-Инвест» (502) с причиной
  сертификата в журнале — отказ в безопасную сторону (второй круг). Что сделать владельцу — по шагам в задаче 1.2.
- **Файл клиента market-data тронут одной строкой.** У перечисления `Exchange` то же имя, что у `Protos.Exchange`
  сервиса данных; в `Clients/MarketData/GrpcMarketFeed.cs` добавлен псевдоним
  `using Exchange = …Protos.Exchange;` (как `TimeRange` в `GrpcHistorySource.cs`). `Exchange.cs` побайтно совпадает с
  файлом ветки `apply/add-moex-shares`; пробное слияние с её `2e89d3b` сливает `GrpcMarketFeed.cs` само, конфликт один —
  список версий миграций в `MigrationTests.cs` (у каждой ветки свои номера).
- **Правки прежних тестов** сверх формы `AccountResponse`: в `MigrationTests` — схема `exchange_accounts` (`uid` и
  `api_key` необязательны, четыре колонки, индекс `broker_account`) и список версий; конструктор в
  `GetAccountBalanceQueryHandlerTests` получил читателя Т-Инвест (ожидания те же); фикстуры фронтенда получили новые
  поля `AccountResponse` и `bybitAccounts` состояния риска. Ожидания Bybit не менялись.
- **«Идёт пересчёт лимитов»** — ответ `503` с просьбой повторить (`BalanceRecountingException`), а не `200` без числа:
  так у Bybit-контракта баланса поле `free` остаётся обязательным. Маржинальная торговля и тариф при этом запоминаются.
- **Состояние риска получило `bybitAccounts`** (в design.md нет): подсказка «Войти» «добавьте аккаунт Bybit в
  «Аккаунтах»» нужна, когда аккаунты есть, но ни одного Bybit; при нуле аккаунтов подсказка прежняя.
- **Мелочи поверх design.md:** «Показать» аккаунта, которого токен больше не видит, — `tradable: false` (во втором круге —
  сразу, `0` рублей, без вызовов о счёте); баланс Bybit
  отвечает `currency: USDT`, `tradable: true`; код `30051` распознаётся при любом статусе gRPC, кроме `DEADLINE_EXCEEDED` (его
  канал отдаёт отменой без `Detail`; уточнено во втором круге, находка 5); канал с
  `ThrowOperationCanceledOnCancellation` даёт `OperationCanceledException` и на истёкший дедлайн, поэтому клиент
  отличает отмену стенда по своему токену отмены; правило адреса проверяется при старте и API, и Worker'а
  (`RequireTInvestEndpoint`), а без хоста — при сборке читателя, всегда строго; «Разобрать» сделку аккаунта не Bybit не
  спрашивает Bybit о позиции (такой сделки через API не бывает).
- **7.2** — владельца: живой Т-Инвест в этой сессии не вызывался ни разу, все тесты ходят в `FakeTInvest`; тестовые
  хосты без заглушки получают читателя, который никуда не ходит.

### Второй круг

Облачная сессия 2026-11-29, ветка `apply/add-tinvest-accounts` (от `96758cb`), по находкам независимого ревью. Каждая
находка — тест, который без правки падал, затем правка; коммит и пуш на находку. Живой Т-Инвест не вызывался, настоящего
токена и сертификата в сессии не было.

1. **Нечитаемый файл корня ломал «Показать» аккаунтов Bybit** (`aede7eb`). (а) `GetAccountBalanceQueryHandler`,
   `AddTInvestAccountCommandHandler` и `GetTInvestBrokerAccountsQueryHandler` получают `Lazy<ITInvestAccountReader>`
   (регистрация — в `TInvestRegistrar`) и строят читателя только на ветке `tinvest` / после проверки полей. (б)
   `TInvestRootCheck` — `IHostedService`, который `RequireTInvestEndpoint` добавляет и API, и Worker'у: файл читается —
   корень берётся; есть, но не читается — старт отказан, сообщение «The root certificate of T-Invest {файл} does not read
   (…)»; нет файла — одно предупреждение «… is absent: T-Invest is reachable only if the system store trusts the chain of
   its certificate». Путь — `TInvestRootFile` в DI (тестам — свой файл). Выбор: Infrastructure получила пакет
   `Microsoft.Extensions.Hosting.Abstractions` 10.0.13 (версия семейства `Microsoft.Extensions.Hosting`) ради
   `IHostedService`; проверка через `ValidateOnStart` смешала бы файл с настройками. DER и PEM читаются оба (проверено).
   Тесты: `TInvestRootFileTests` (Bybit при читателе, который не строится; пустой и чужой файл у API и Worker'а; нет
   файла — по одному предупреждению; читаемый файл — корень в канале, без предупреждения), модульный тест обработчика с
   `Lazy`, который бросает. В живом API Development без файла — ровно одно предупреждение.
2. **Без файла стенд молча не доходил до Т-Инвест** (`04b5c66`). Срыв рукопожатия на сертификате (`AuthenticationException`
   внутри исключения канала, статус канала — `Internal`) — `ExchangeUntrustedException` (новое, в
   `Application/Exceptions`), API — 502 «Стенд не доверяет сертификату Т-Инвест: положите корневой сертификат
   russian_trusted_root_ca.cer в Clients/TInvest/Certificates рядом с приложением.». Журнал: «T-Invest is not trusted for
   {вызов}: the TLS connection failed on the certificate of the server, AuthenticationException: …; … the root file …»;
   «недоступен» теперь пишет самое внутреннее исключение (`SocketException: Connection refused`), а не «see inner
   exception». `TInvestRootOutputTests` копирует исходники бэкенда во временную папку, кладёт пустышку
   `Fixtures/TInvest/dummy-root.cer` (не сертификат) в папку корня копии и публикует API и Worker — файл есть в `bin` и в
   выводе `dotnet publish` обоих. `.dockerignore` проверен сборкой контекста (`FROM scratch`, `COPY backend/`), образ
   Worker'а собран по его Dockerfile из временного контекста с пустышкой — файл в `/app/Clients/TInvest/Certificates/`
   (в копию Dockerfile добавлены только две строки доверия прокси песочницы для `restore`). Образ API здесь не собран:
   Docker Hub ответил 429 на `node:22`; его бэкенд-часть та же (`COPY backend/`, `dotnet publish`, `COPY --from=build`).
   Что сделать владельцу с настоящим файлом — шаги в задаче 1.2.
3. **HTTP 401/403 не от брокера** (`e23486c`). `UNAUTHENTICATED` / `PERMISSION_DENIED` — «токен не принят» только с
   числом брокера в `Detail`; без числа — «Т-Инвест не отвечает» (503), страница в журнал не идёт. `FakeTInvest.Html`
   отвечает методу страницей HTML с кодом HTTP.
4. **Счёт пропал у токена** (`d43de41`). Ответ сразу: `0` рублей, `tradable: false`, запомненные маржинальная торговля и
   тариф прежние, ни `GetPositions`, ни `GetMarginAttributes`. `FakeTInvest` отказывает в них счёту, которого нет в
   `GetAccounts`, — `NOT_FOUND` `50002`: что отвечает настоящий, покажет 7.2. Выбор `0`, а не отказа: обещанный
   `tradable: false` и осторожная сторона решения 5.
5. **`30051` при любом статусе** (`903db2b`). Число решает первым; проверены `InvalidArgument`, `FailedPrecondition`,
   `NotFound`, `OutOfRange`, `AlreadyExists`, `Unimplemented`, `Unknown`, `DataLoss`, `Unauthenticated`,
   `PermissionDenied`, `Unavailable`, `Internal`, `Aborted`, `ResourceExhausted`. Исключение — `DEADLINE_EXCEEDED`: канал с
   `ThrowOperationCanceledOnCancellation` отдаёт его отменой без `Detail`, числа не видно — «биржа недоступна» (тест
   есть); заметка выше и design.md поправлены.
6. **Устаревший список Bybit** (`3bf7c8d`). Переименование и удаление правят по ответу сервера все списки под
   `['accounts']` (`setQueriesData`) и перечитывают списки одной биржи (`['accounts', биржа]`). Список самого раздела
   не перечитывается, как и раньше: прежние тесты раздела отвечают неизменным списком и без этого падали бы. Тест: «Риск»
   после удаления и переименования, пока список Bybit не отвечает, не предлагает ни удалённого, ни прежнего имени.
7. **Вид токена** (`a26ab8f`). `TInvestAccountRules.CheckToken`: после обрезки краёв — только печатный ASCII (`!`…`~`);
   иначе 422 `InvalidToken` у поля «Токен» в «Найти счета» и «Сохранить», без вызова. Клиент сам отклоняет такой токен до
   сборки заголовков (`ExchangeKeyRejectedException`, запись в журнале без значения) и вырезает токен из причины отказа в
   журнале. Тесты: правила (пробел, `\n`, `\r\n`, `\t`, `\0`, `DEL`, кириллица, NBSP, `U+200B`), оба обработчика, клиент
   на `FakeTInvest` (ни вызова, ни токена в исключениях и журнале, в том числе `\r\n` с подложенным заголовком), API.

Правки прежних тестов: конструкторы обработчиков в модульных тестах получили `Lazy` (ожидания те же, у Bybit — тоже);
в `TInvestCertificatesTests` самоподписанный сертификат и цепочка без корня теперь ждут `ExchangeUntrustedException`
вместо `ExchangeUnavailableException`; тестовые хосты (`BenchTestApplication`, `WorkerHost`) получили необязательный
`overrides`. Ожидания тестов Bybit не менялись.

Числа: сборка `dotnet build ProfitFox.slnx --configuration Release --no-incremental` — 0 предупреждений, 0 ошибок;
проверка однострочных `<summary>` — чисто. Тесты бэкенда: unit 1206 (было 1187, +19), интеграционные 917 (было 878,
+39), все зелёные. Фронтенд: 595 в 43 файлах (было 594, +1), typecheck, lint, format, build — чисто.
`openspec validate add-tinvest-accounts --strict` — валидно. `/openapi/v1.json` тем же способом, что в «Итоге»: SHA-256
`f9f82c3a…46001` — тот же, API не изменился, `schema.d.ts` не пересобирался.

Не сделано: файл корня и 7.2 — владельца (1.2 и 7.2 не отмечены). Колонка «Права ключа» при `tradable: false` по-прежнему
пишет «только чтение» и для счёта, которого токен больше не видит: ответ API этих двух случаев не различает, а менять
контракт ради подписи ревью не просило.

