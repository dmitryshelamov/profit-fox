import { api, type RequestError, type Schemas, unwrap } from './client';
import { type Written, written } from './signals';

/**
 * An account of an exchange (change add-exchange-accounts, spec exchange-accounts «Список аккаунтов»): of Bybit with its
 * UID and key, or of T-Invest (change add-tinvest-accounts) with its account at the broker; it has no secret and no token.
 */
export type Account = Schemas['AccountResponse'];

/** An account a token of T-Invest sees, with whether it can be an account of the bench. */
export type BrokerAccount = Schemas['TInvestBrokerAccountResponse'];

/** The exchange of an account as the API names it. */
export type Exchange = 'bybit' | 'tinvest';

/** The key of the list of accounts. */
export const accountsKey = ['accounts'] as const;

/** The key of the list of the accounts of one exchange: under {@link accountsKey}, so a change of the list renews it. */
export function exchangeAccountsKey(exchange: Exchange) {
  return [...accountsKey, exchange] as const;
}

/** The accounts in the order they were added. */
export async function listAccounts(): Promise<Account[]> {
  return unwrap(await api.GET('/api/accounts'));
}

/**
 * The accounts of one exchange in the order they were added: the entry dialog and «Риск» take the accounts of Bybit (change
 * add-tinvest-accounts, spec «Аккаунт торгует на своей бирже»).
 */
export async function listExchangeAccounts(exchange: Exchange): Promise<Account[]> {
  return unwrap(await api.GET('/api/accounts', { params: { query: { exchange } } }));
}

/** Whether the account is one of T-Invest. */
export function isTInvest(account: Pick<Account, 'exchange'>): boolean {
  return account.exchange === 'tinvest';
}

/**
 * Adds an account: the server asks Bybit what the key may do before it saves anything. A field, a key Bybit or the rules
 * refuse comes back as errors at `name`, `apiKey` or `secret`; Bybit that did not answer, or refused otherwise, throws.
 */
export async function addAccount(
  name: string,
  apiKey: string,
  secret: string,
): Promise<Written<Account>> {
  return written(await api.POST('/api/accounts', { body: { name, apiKey, secret } }));
}

/**
 * The accounts the token of T-Invest sees (change add-tinvest-accounts, spec «Счета токена Т-Инвест»): the token goes in the
 * body of a POST; nothing is kept. A token T-Invest does not take comes back as an error at `token`; T-Invest that did not
 * answer throws.
 */
export async function findBrokerAccounts(token: string): Promise<Written<BrokerAccount[]>> {
  return written(await api.POST('/api/accounts/tinvest/brokers', { body: { token } }));
}

/**
 * Adds an account of T-Invest: the server asks T-Invest the accounts of the token anew before it saves anything. A refusal
 * comes back as errors at `name`, `token` or `brokerAccount`.
 */
export async function addTInvestAccount(
  name: string,
  token: string,
  brokerAccount: string,
): Promise<Written<Account>> {
  return written(await api.POST('/api/accounts/tinvest', { body: { name, token, brokerAccount } }));
}

/** Gives an account a new name; a taken or empty name comes back as an error at `name`. */
export async function renameAccount(id: string, name: string): Promise<Written<Account>> {
  return written(await api.PUT('/api/accounts/{id}', { params: { path: { id } }, body: { name } }));
}

/** Removes an account with its encrypted secret. */
export async function deleteAccount(id: string): Promise<void> {
  const result = await api.DELETE('/api/accounts/{id}', { params: { path: { id } } });
  if (!result.response.ok) {
    unwrap(result);
  }
}

/**
 * The free money of an account read at its exchange now, or why the exchange or the bench could not tell it. An answer may
 * also say that the money was not read (`read: false`, with `notRead` as the reason): the token of T-Invest no longer sees
 * the account at the broker, and `free` is then a nought that is no balance.
 */
export type Balance =
  | {
      readonly ok: true;
      readonly free: number;
      readonly marginMode: string | null;
      readonly currency: string;
      readonly tariff: string | null;
      readonly tradable: boolean;
      readonly read: boolean;
      readonly notRead: string | null;
    }
  | { readonly ok: false; readonly reason: string };

/**
 * The money of the unified account free for a new position, in USDT, and its margin mode now (design.md, decisions 7 and
 * 11); for an account of T-Invest the free roubles, its margin trading, the tariff and whether the token may still trade.
 * A refusal is a value: a key Bybit or a token T-Invest no longer takes (422), a secret that does not read (409), the
 * exchange down or the broker counting the limits (503) or another refusal (502).
 */
export async function accountBalance(id: string): Promise<Balance> {
  const result = await api.GET('/api/accounts/{id}/balance', { params: { path: { id } } });
  if (result.response.ok && result.data) {
    return {
      ok: true,
      free: Number(result.data.free),
      marginMode: result.data.marginMode ?? null,
      currency: result.data.currency ?? 'USDT',
      tariff: result.data.tariff ?? null,
      tradable: result.data.tradable ?? true,
      read: result.data.read ?? true,
      notRead: result.data.notRead ?? null,
    };
  }

  const error = (result.error ?? {}) as {
    errors?: RequestError[];
    detail?: string;
    title?: string;
  };
  const reason =
    error.errors?.map((problem) => problem.reason).join('; ') ??
    error.detail ??
    error.title ??
    result.response.statusText;
  const atToken = error.errors?.some((problem) => problem.field === 'token') ?? false;
  return {
    ok: false,
    reason: result.response.status === 422 && !atToken ? `Bybit отклоняет ключ: ${reason}` : reason,
  };
}

/** Free USDT with a space between the thousands and two digits after the point: `1 250.40`. */
export function freeText(free: number): string {
  const [whole = '0', fraction = '00'] = Math.abs(free).toFixed(2).split('.');
  const grouped = whole.replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
  return `${free < 0 ? '−' : ''}${grouped}.${fraction}`;
}

const marginModes: Readonly<Record<string, string>> = {
  ISOLATED_MARGIN: 'изолированная',
  REGULAR_MARGIN: 'кросс',
  PORTFOLIO_MARGIN: 'портфельная',
  MARGIN_ENABLED: 'включена',
  MARGIN_DISABLED: 'выключена',
};

/** Free roubles as {@link freeText} writes USDT, with the sign of the rouble: `150 000.50 ₽`. */
export function rublesText(free: number): string {
  return `${freeText(free)} ₽`;
}

/**
 * The margin mode of an account in words (spec exchange-accounts «Режим маржи аккаунта»): «изолированная», «кросс»,
 * «портфельная»; for an account of T-Invest its margin trading — «включена», «выключена»; a mode the bench does not know,
 * or none, is «—».
 */
export function marginModeText(mode: string | null | undefined): string {
  return (mode && marginModes[mode]) ?? '—';
}
