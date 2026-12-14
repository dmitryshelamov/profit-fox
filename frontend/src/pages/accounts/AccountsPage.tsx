import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { type FormEvent, useState } from 'react';

import {
  type Account,
  accountBalance,
  accountsKey,
  addAccount,
  addTInvestAccount,
  type Balance,
  type BrokerAccount,
  deleteAccount,
  type Exchange,
  findBrokerAccounts,
  freeText,
  isTInvest,
  listAccounts,
  marginModeText,
  renameAccount,
  rublesText,
} from '@/api/accounts';
import type { RequestError } from '@/api/client';
import { localMoment, zoneLabel } from '@/shared/time';
import { Button } from '@/shared/ui/Button';
import { Dialog } from '@/shared/ui/Dialog';
import { Menu } from '@/shared/ui/Menu';
import { Page, PageTitle } from '@/shared/ui/Page';
import { Table, Td, Th, Tr } from '@/shared/ui/Table';
import { TextField } from '@/shared/ui/TextField';

/** The only set of permissions the bench takes (design.md, decision 8): the table writes it as words. */
const permissions = 'торговля · бессрочные';

/** The exchanges of an account in words. */
const exchangeNames: Readonly<Record<Exchange, string>> = { bybit: 'Bybit', tinvest: 'Т-Инвест' };

/** The name of the exchange of an account, or the name the API gave for one the page does not know. */
function exchangeName(account: Account): string {
  return exchangeNames[account.exchange as Exchange] ?? account.exchange;
}

/** What a dialog of the page is open for. */
type Asked =
  | { readonly kind: 'add' }
  | { readonly kind: 'rename'; readonly account: Account }
  | { readonly kind: 'delete'; readonly account: Account };

/**
 * «Аккаунты» (change add-exchange-accounts, spec exchange-accounts «Раздел «Аккаунты»»): the accounts with their exchange,
 * the permissions of their keys, the margin mode kept at the addition or at the last «Показать» (the list does not call
 * the exchange), the free money of each by its button, the menu of a row with a new name and the removal,
 * and the dialog «Новый аккаунт». An account of T-Invest (change add-tinvest-accounts) shows its account at the broker in
 * place of the UID and the key, «полный доступ» with the tariff, its margin trading and free roubles. The secret and the
 * token never come back from the server; a balance lives on the page until it is left.
 */
export function AccountsPage() {
  const client = useQueryClient();
  const accounts = useQuery({ queryKey: accountsKey, queryFn: listAccounts });
  const [asked, setAsked] = useState<Asked | null>(null);
  const [balances, setBalances] = useState<Readonly<Record<string, Balance | 'loading'>>>({});
  const rows = accounts.data ?? [];

  // The margin mode is read again with the balance and kept by the server: the row shows the one read now.
  const showBalance = async (account: Account) => {
    setBalances((old) => ({ ...old, [account.id]: 'loading' }));
    let balance: Balance;
    try {
      balance = await accountBalance(account.id);
    } catch {
      balance = { ok: false, reason: 'Стенд не ответил' };
    }

    setBalances((old) => ({ ...old, [account.id]: balance }));
    if (balance.ok) {
      const { marginMode, tariff } = balance;
      client.setQueryData<Account[]>(accountsKey, (old) =>
        old?.map((row) =>
          row.id !== account.id
            ? row
            : isTInvest(row)
              ? { ...row, marginMode, tariff }
              : { ...row, marginMode },
        ),
      );
    }
  };
  // One currency in the table names it in the header; with both, each number has its own.
  const mixed = rows.some(isTInvest);

  return (
    <Page>
      <PageTitle
        title="Аккаунты"
        hint="Ключи Bybit и токены Т-Инвест для сделок. Секрет и токен хранятся зашифрованными и после сохранения не показываются."
      >
        {rows.length > 0 && (
          <Button variant="primary" onClick={() => setAsked({ kind: 'add' })}>
            + Добавить аккаунт
          </Button>
        )}
      </PageTitle>

      {accounts.isPending && <p className="text-muted">Загрузка…</p>}
      {accounts.isError && (
        <p role="alert" className="text-err">
          {accounts.error.message}
        </p>
      )}
      {accounts.data?.length === 0 && (
        <section aria-label="Аккаунтов нет" className="flex flex-col items-start gap-3">
          <p className="text-muted">
            Аккаунтов нет. Аккаунт Bybit нужен для сделок по идеям: добавьте ключ API с правом
            торговли бессрочными контрактами.
          </p>
          <Button variant="primary" onClick={() => setAsked({ kind: 'add' })}>
            + Добавить аккаунт
          </Button>
        </section>
      )}
      {rows.length > 0 && (
        <section className="flex flex-col gap-3">
          <Table label="Аккаунты">
            <thead>
              <tr>
                <Th className="w-[110px]">Биржа</Th>
                <Th className="w-[210px]">Имя</Th>
                <Th className="w-[140px]">UID</Th>
                <Th className="w-[250px]">Ключ API</Th>
                <Th className="w-[200px]">Права ключа</Th>
                <Th className="w-[140px]">Режим маржи</Th>
                <Th className="w-[170px]">{mixed ? 'Свободно' : 'Свободно, USDT'}</Th>
                <Th>Добавлен, {zoneLabel()}</Th>
                <Th className="w-px">
                  <span className="sr-only">Действия</span>
                </Th>
              </tr>
            </thead>
            <tbody>
              {rows.map((account) => (
                <Tr key={account.id} aria-label={`Аккаунт ${account.name}`} className="h-[52px]">
                  <Td className="text-muted">{exchangeName(account)}</Td>
                  <Td className="font-semibold">{account.name}</Td>
                  {isTInvest(account) ? (
                    <Td colSpan={2} className="font-mono">
                      {`${account.brokerAccount ?? ''} · ${account.brokerAccountName ?? ''}`}
                    </Td>
                  ) : (
                    <>
                      <Td className="font-mono text-muted">{String(account.uid)}</Td>
                      <Td className="font-mono">{account.apiKey}</Td>
                    </>
                  )}
                  <Td className="text-muted">
                    <Rights account={account} balance={balances[account.id]} />
                  </Td>
                  <Td className="text-muted">{marginModeText(account.marginMode)}</Td>
                  <Td>
                    <BalanceCell
                      account={account}
                      balance={balances[account.id]}
                      named={mixed}
                      onShow={() => void showBalance(account)}
                    />
                  </Td>
                  <Td className="font-mono text-muted">
                    {localMoment(Date.parse(account.createdAt))}
                  </Td>
                  <Td>
                    <span className="flex justify-end">
                      <Menu
                        label={`Действия ${account.name}`}
                        items={[
                          {
                            label: 'Переименовать',
                            onSelect: () => setAsked({ kind: 'rename', account }),
                          },
                          {
                            label: 'Удалить',
                            danger: true,
                            onSelect: () => setAsked({ kind: 'delete', account }),
                          },
                        ]}
                      />
                    </span>
                  </Td>
                </Tr>
              ))}
            </tbody>
          </Table>
          <p className="text-xs text-muted">
            {mixed
              ? 'Баланс читается у биржи по кнопке и не хранится.'
              : 'Баланс читается у Bybit по кнопке и не хранится.'}
          </p>
        </section>
      )}

      {asked?.kind === 'add' && <AddDialog onClose={() => setAsked(null)} />}
      {asked?.kind === 'rename' && (
        <RenameDialog account={asked.account} onClose={() => setAsked(null)} />
      )}
      {asked?.kind === 'delete' && (
        <DeleteDialog account={asked.account} onClose={() => setAsked(null)} />
      )}
    </Page>
  );
}

/**
 * The permissions of a row: those of a key of Bybit, or for T-Invest «полный доступ» with the tariff — «только чтение» in
 * red once a «Показать» told that the token may no longer trade (spec exchange-accounts «Доступ стал только чтением»), and
 * «нет доступа к счёту» once it told that the token no longer sees the account («Счёт пропал у токена»).
 */
function Rights({
  account,
  balance,
}: {
  readonly account: Account;
  readonly balance: Balance | 'loading' | undefined;
}) {
  if (!isTInvest(account)) {
    return <>{permissions}</>;
  }

  if (balance !== undefined && balance !== 'loading' && balance.ok && !balance.read) {
    return <span className="text-err">нет доступа к счёту</span>;
  }

  if (balance !== undefined && balance !== 'loading' && balance.ok && !balance.tradable) {
    return <span className="text-err">только чтение</span>;
  }

  return <>{account.tariff ? `полный доступ · ${account.tariff}` : 'полный доступ'}</>;
}

/**
 * The free money of a row (spec exchange-accounts «Баланс в строке», «Рубли в строке»): «Показать» until it is asked, then
 * the number — roubles with ₽, USDT named when the table has both — with a button that reads it again, or the refusal in
 * red. An answer that says the money was not read («Счёт пропал у токена») shows «—» with its reason in red, never a
 * nought that looks like a balance.
 */
function BalanceCell({
  account,
  balance,
  named,
  onShow,
}: {
  readonly account: Account;
  readonly balance: Balance | 'loading' | undefined;
  readonly named: boolean;
  readonly onShow: () => void;
}) {
  const exchange = isTInvest(account) ? 'Т-Инвест' : 'Bybit';
  if (balance === undefined) {
    return (
      <Button aria-label={`Показать баланс ${account.name}`} onClick={onShow}>
        Показать
      </Button>
    );
  }

  if (balance === 'loading') {
    return <span className="text-muted">Читаем у {exchange}…</span>;
  }

  return (
    <span className="flex items-center gap-2">
      {balance.ok && !balance.read ? (
        <>
          <span className="font-mono" data-testid={`free-${account.id}`}>
            —
          </span>
          <span role="alert" className="text-xs text-err">
            {balance.notRead ?? `${exchange} не прочитал баланс`}
          </span>
        </>
      ) : balance.ok ? (
        <span className="whitespace-nowrap font-mono" data-testid={`free-${account.id}`}>
          {balance.currency === 'RUB'
            ? rublesText(balance.free)
            : named
              ? `${freeText(balance.free)} USDT`
              : freeText(balance.free)}
        </span>
      ) : (
        <span role="alert" className="text-xs text-err">
          {balance.reason}
        </span>
      )}
      <button
        type="button"
        aria-label={`Обновить баланс ${account.name}`}
        title={`Прочитать у ${exchange} ещё раз`}
        className="cursor-pointer rounded px-1 text-muted hover:text-text"
        onClick={onShow}
      >
        ↻
      </button>
    </span>
  );
}

// The errors of a field, or of none: a key refused by Bybit or by the rules names what to do with it; a token refused by
// T-Invest says so itself.
function errorsAt(errors: readonly RequestError[], field: string | null): string[] {
  return errors
    .filter((error) => (field === null ? !error.field : error.field === field))
    .map((error) =>
      error.code === 'KeyRejected' ? `Bybit не принял ключ: ${error.reason}` : error.reason,
    );
}

function FieldError({ id, reasons }: { readonly id: string; readonly reasons: readonly string[] }) {
  return reasons.length === 0 ? null : (
    <span id={id} role="alert" className="text-xs text-err">
      {reasons.join('; ')}
    </span>
  );
}

/**
 * «Новый аккаунт» (spec exchange-accounts «Отказ в диалоге», «Идёт проверка»): the exchange first, then for Bybit the name,
 * the API key and the secret, hidden as it is typed. While Bybit checks the key the button waits; any refusal of the server
 * keeps the dialog open, tells why under its field and empties the secret. For T-Invest (change add-tinvest-accounts) the
 * form is {@link TInvestForm}.
 */
function AddDialog({ onClose }: { readonly onClose: () => void }) {
  const client = useQueryClient();
  const [exchange, setExchange] = useState<Exchange>('bybit');
  const [tinvestBusy, setTInvestBusy] = useState(false);
  const [name, setName] = useState('');
  const [apiKey, setApiKey] = useState('');
  const [secret, setSecret] = useState('');
  const [errors, setErrors] = useState<readonly RequestError[]>([]);
  const add = useMutation({
    mutationFn: () => addAccount(name, apiKey, secret),
    onSuccess: (result) => {
      if (result.ok) {
        client.setQueryData<Account[]>(accountsKey, (old) => [...(old ?? []), result.value]);
        void client.invalidateQueries({ queryKey: accountsKey });
        onClose();
      } else {
        setErrors(result.errors);
        setSecret('');
      }
    },
    onError: (failure) => {
      setErrors([{ code: 'Failed', reason: failure.message }]);
      setSecret('');
    },
  });

  const submit = (event: FormEvent) => {
    event.preventDefault();
    setErrors([]);
    add.mutate();
  };

  const nameErrors = errorsAt(errors, 'name');
  const keyErrors = errorsAt(errors, 'apiKey');
  const secretErrors = errorsAt(errors, 'secret');
  const general = errorsAt(errors, null);

  return (
    <Dialog
      label="Новый аккаунт"
      className="w-[520px]"
      onClose={add.isPending || tinvestBusy ? undefined : onClose}
    >
      <div className="flex items-center justify-between">
        <h2 className="text-base font-bold">Новый аккаунт</h2>
        <button
          type="button"
          aria-label="Закрыть"
          disabled={add.isPending || tinvestBusy}
          className="cursor-pointer text-lg leading-none text-muted hover:text-text disabled:cursor-not-allowed"
          onClick={onClose}
        >
          ×
        </button>
      </div>
      <div role="radiogroup" aria-label="Биржа" className="flex gap-2">
        {(['bybit', 'tinvest'] as const).map((choice) => (
          <Button
            key={choice}
            role="radio"
            aria-checked={exchange === choice}
            variant={exchange === choice ? 'primary' : undefined}
            disabled={add.isPending || tinvestBusy}
            onClick={() => setExchange(choice)}
          >
            {exchangeNames[choice]}
          </Button>
        ))}
      </div>
      {exchange === 'tinvest' ? (
        <TInvestForm onClose={onClose} onBusy={setTInvestBusy} />
      ) : (
        <form className="flex flex-col gap-4" onSubmit={submit}>
          <label className="flex flex-col gap-1.5 text-xs text-muted">
            Имя
            <TextField
              aria-label="Имя"
              autoFocus
              maxLength={60}
              value={name}
              aria-invalid={nameErrors.length > 0}
              aria-describedby={nameErrors.length > 0 ? 'account-name-error' : undefined}
              className={nameErrors.length > 0 ? 'border-err' : ''}
              onChange={(event) => setName(event.target.value)}
            />
            <FieldError id="account-name-error" reasons={nameErrors} />
          </label>
          <label className="flex flex-col gap-1.5 text-xs text-muted">
            Ключ API
            <TextField
              aria-label="Ключ API"
              mono
              autoComplete="off"
              spellCheck={false}
              value={apiKey}
              aria-invalid={keyErrors.length > 0}
              aria-describedby={keyErrors.length > 0 ? 'account-key-error' : undefined}
              className={keyErrors.length > 0 ? 'border-err' : ''}
              onChange={(event) => setApiKey(event.target.value)}
            />
            <FieldError id="account-key-error" reasons={keyErrors} />
          </label>
          <label className="flex flex-col gap-1.5 text-xs text-muted">
            Секрет
            <TextField
              aria-label="Секрет"
              type="password"
              mono
              autoComplete="off"
              spellCheck={false}
              value={secret}
              aria-invalid={secretErrors.length > 0}
              aria-describedby={secretErrors.length > 0 ? 'account-secret-error' : undefined}
              className={secretErrors.length > 0 ? 'border-err' : ''}
              onChange={(event) => setSecret(event.target.value)}
            />
            <FieldError id="account-secret-error" reasons={secretErrors} />
          </label>
          <p className="text-xs text-muted">
            Ключ проверяется у Bybit при сохранении. Нужны: единый торговый аккаунт, право торговли
            бессрочными контрактами. Запрещено: право вывода.
          </p>
          {general.length > 0 && (
            <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
              {general.join('; ')}
            </p>
          )}
          <span className="flex justify-end gap-2">
            <Button disabled={add.isPending} onClick={onClose}>
              Отмена
            </Button>
            <Button type="submit" variant="primary" disabled={add.isPending}>
              {add.isPending ? 'Проверяем ключ' : 'Проверить и сохранить'}
            </Button>
          </span>
        </form>
      )}
    </Dialog>
  );
}

/**
 * The form of an account of T-Invest (change add-tinvest-accounts, spec exchange-accounts «Аккаунт Т-Инвест в диалоге
 * добавления»): the name and the token, hidden as it is typed; «Найти счета» asks the server for the accounts of the token,
 * and one of them is chosen — an account that cannot be one of the bench is disabled with its reason, a single suitable one
 * is chosen at once. A change of the token empties the list. A refusal of the save keeps the dialog open, tells why under
 * the list and empties the token.
 */
function TInvestForm({
  onClose,
  onBusy,
}: {
  readonly onClose: () => void;
  readonly onBusy: (busy: boolean) => void;
}) {
  const client = useQueryClient();
  const [name, setName] = useState('');
  const [token, setToken] = useState('');
  const [found, setFound] = useState<readonly BrokerAccount[] | null>(null);
  const [chosen, setChosen] = useState<string | null>(null);
  const [errors, setErrors] = useState<readonly RequestError[]>([]);
  const [saveErrors, setSaveErrors] = useState<readonly RequestError[]>([]);

  const find = useMutation({
    mutationFn: () => findBrokerAccounts(token),
    onMutate: () => onBusy(true),
    onSettled: () => onBusy(false),
    onSuccess: (result) => {
      if (result.ok) {
        setFound(result.value);
        const suitable = result.value.filter((account) => account.suitable);
        setChosen(suitable.length === 1 ? suitable[0]!.id : null);
      } else {
        setErrors(result.errors);
      }
    },
    onError: (failure) => setErrors([{ code: 'Failed', reason: failure.message }]),
  });

  const save = useMutation({
    mutationFn: () => addTInvestAccount(name, token, chosen ?? ''),
    onMutate: () => onBusy(true),
    onSettled: () => onBusy(false),
    onSuccess: (result) => {
      if (result.ok) {
        client.setQueryData<Account[]>(accountsKey, (old) => [...(old ?? []), result.value]);
        void client.invalidateQueries({ queryKey: accountsKey });
        onClose();
      } else {
        setSaveErrors(result.errors);
        setToken('');
      }
    },
    onError: (failure) => {
      setSaveErrors([{ code: 'Failed', reason: failure.message }]);
      setToken('');
    },
  });

  const changeToken = (value: string) => {
    setToken(value);
    setFound(null);
    setChosen(null);
    setSaveErrors([]);
  };

  const busy = find.isPending || save.isPending;
  const nameErrors = errorsAt(saveErrors, 'name');
  const tokenErrors = errorsAt(errors, 'token');
  const general = errorsAt(errors, null);
  const saveReasons = [
    ...errorsAt(saveErrors, 'token'),
    ...errorsAt(saveErrors, 'brokerAccount'),
    ...errorsAt(saveErrors, null),
  ];

  return (
    <form
      className="flex flex-col gap-4"
      onSubmit={(event) => {
        event.preventDefault();
        setSaveErrors([]);
        save.mutate();
      }}
    >
      <label className="flex flex-col gap-1.5 text-xs text-muted">
        Имя
        <TextField
          aria-label="Имя"
          autoFocus
          maxLength={60}
          value={name}
          aria-invalid={nameErrors.length > 0}
          aria-describedby={nameErrors.length > 0 ? 'tinvest-name-error' : undefined}
          className={nameErrors.length > 0 ? 'border-err' : ''}
          onChange={(event) => setName(event.target.value)}
        />
        <FieldError id="tinvest-name-error" reasons={nameErrors} />
      </label>
      <label className="flex flex-col gap-1.5 text-xs text-muted">
        Токен
        <TextField
          aria-label="Токен"
          type="password"
          mono
          autoComplete="off"
          spellCheck={false}
          value={token}
          aria-invalid={tokenErrors.length > 0}
          aria-describedby={tokenErrors.length > 0 ? 'tinvest-token-error' : undefined}
          className={tokenErrors.length > 0 ? 'border-err' : ''}
          onChange={(event) => changeToken(event.target.value)}
        />
        <FieldError id="tinvest-token-error" reasons={tokenErrors} />
      </label>
      <span className="flex">
        <Button
          disabled={token.trim() === '' || busy}
          onClick={() => {
            setErrors([]);
            setSaveErrors([]);
            find.mutate();
          }}
        >
          {find.isPending ? 'Ищем счета' : 'Найти счета'}
        </Button>
      </span>
      {found !== null && (
        <div role="radiogroup" aria-label="Счета токена" className="flex flex-col gap-2">
          {found.length === 0 && (
            <p className="text-xs text-muted">Токен не видит ни одного счёта.</p>
          )}
          {found.map((account) => (
            <label
              key={account.id}
              className={`flex items-start gap-2 text-sm ${account.suitable ? '' : 'text-muted'}`}
            >
              <input
                type="radio"
                name="tinvest-account"
                aria-label={`Счёт ${account.id}`}
                checked={chosen === account.id}
                disabled={!account.suitable || busy}
                onChange={() => setChosen(account.id)}
              />
              <span className="flex flex-col">
                <span className="font-mono">{`${account.id} · ${account.name}`}</span>
                {account.reason && <span className="text-xs">{account.reason}</span>}
              </span>
            </label>
          ))}
        </div>
      )}
      {saveReasons.length > 0 && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          {saveReasons.join('; ')}
        </p>
      )}
      <p className="text-xs text-muted">
        Нужен токен с полным доступом к открытому брокерскому счёту. Выпустите для стенда отдельный
        токен, не тот, что у сервиса данных: Т-Инвест считает лимиты запросов на токен.
      </p>
      {general.length > 0 && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          {general.join('; ')}
        </p>
      )}
      <span className="flex justify-end gap-2">
        <Button disabled={busy} onClick={onClose}>
          Отмена
        </Button>
        <Button
          type="submit"
          variant="primary"
          disabled={chosen === null || token.trim() === '' || busy}
        >
          {save.isPending ? 'Проверяем счёт' : 'Сохранить'}
        </Button>
      </span>
    </form>
  );
}

/**
 * The lists of the accounts of one exchange under {@link accountsKey} — those the entry dialog and «Риск» read — and not
 * the list of this page, which takes the answer of the server as it is.
 */
const exchangeLists = {
  queryKey: accountsKey,
  predicate: (query: { readonly queryKey: readonly unknown[] }) =>
    query.queryKey.length > accountsKey.length,
};

/** A new name of an account (spec exchange-accounts «Переименование аккаунта»); a refusal is told under the field. */
function RenameDialog({
  account,
  onClose,
}: {
  readonly account: Account;
  readonly onClose: () => void;
}) {
  const client = useQueryClient();
  const [name, setName] = useState(account.name);
  const [errors, setErrors] = useState<readonly RequestError[]>([]);
  const rename = useMutation({
    mutationFn: () => renameAccount(account.id, name),
    onSuccess: (result) => {
      if (result.ok) {
        // Every list of the accounts — this one and those of one exchange the entry and «Риск» read — takes the new name
        // at once; the lists of one exchange are read again.
        client.setQueriesData<Account[]>({ queryKey: accountsKey }, (old) =>
          old?.map((row) => (row.id === result.value.id ? result.value : row)),
        );
        void client.invalidateQueries(exchangeLists);
        onClose();
      } else {
        setErrors(result.errors);
      }
    },
    onError: (failure) => setErrors([{ code: 'Failed', reason: failure.message }]),
  });
  const reasons = [...errorsAt(errors, 'name'), ...errorsAt(errors, null)];

  return (
    <Dialog
      label={`Переименовать аккаунт ${account.name}`}
      title="Переименовать аккаунт"
      onClose={onClose}
    >
      <form
        className="flex flex-col gap-4"
        onSubmit={(event) => {
          event.preventDefault();
          setErrors([]);
          rename.mutate();
        }}
      >
        <label className="flex flex-col gap-1.5 text-xs text-muted">
          Новое имя
          <TextField
            aria-label="Новое имя"
            autoFocus
            maxLength={60}
            value={name}
            aria-invalid={reasons.length > 0}
            className={reasons.length > 0 ? 'border-err' : ''}
            onChange={(event) => setName(event.target.value)}
          />
          <FieldError id="account-rename-error" reasons={reasons} />
        </label>
        <span className="flex justify-end gap-2">
          <Button onClick={onClose}>Отмена</Button>
          <Button type="submit" variant="primary" disabled={name.trim() === '' || rename.isPending}>
            Переименовать
          </Button>
        </span>
      </form>
    </Dialog>
  );
}

/** The question before a removal (spec exchange-accounts «Подтверждение удаления»): it names the account. */
function DeleteDialog({
  account,
  onClose,
}: {
  readonly account: Account;
  readonly onClose: () => void;
}) {
  const client = useQueryClient();
  const [error, setError] = useState<string | null>(null);
  const remove = useMutation({
    mutationFn: () => deleteAccount(account.id),
    onSuccess: () => {
      // Every list of the accounts loses the removed one at once, so the entry and «Риск» never offer it; the lists of one
      // exchange are read again.
      client.setQueriesData<Account[]>({ queryKey: accountsKey }, (old) =>
        old?.filter((row) => row.id !== account.id),
      );
      void client.invalidateQueries(exchangeLists);
      onClose();
    },
    onError: (failure) => setError(failure.message),
  });

  return (
    <Dialog label={`Удалить аккаунт ${account.name}`} title="Удалить аккаунт" onClose={onClose}>
      <p>
        Удалить аккаунт «{account.name}»? Стенд забудет ключ и его секрет; сам ключ на Bybit
        останется, его можно удалить там.
      </p>
      {error !== null && (
        <p role="alert" className="rounded-md bg-err-bg px-3 py-2 text-xs text-err">
          {error}
        </p>
      )}
      <span className="flex justify-end gap-2">
        <Button onClick={onClose}>Отмена</Button>
        <Button
          variant="danger"
          className="border border-err"
          disabled={remove.isPending}
          onClick={() => remove.mutate()}
        >
          Удалить
        </Button>
      </span>
    </Dialog>
  );
}
