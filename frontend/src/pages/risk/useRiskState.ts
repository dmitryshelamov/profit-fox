import { useQuery } from '@tanstack/react-query';

import { getRiskState, type RiskExchange, riskRefreshMs, riskStateKeyOf } from '@/api/risk';

/**
 * The state of the risk module of an exchange, read again every 5 s; observers of one page share one request. Bybit when no
 * exchange is given.
 */
export function useRiskState(exchange: RiskExchange = 'bybit') {
  return useQuery({
    queryKey: riskStateKeyOf(exchange),
    queryFn: () => getRiskState(exchange),
    refetchInterval: riskRefreshMs,
    // Read again in 5 s anyway: a failed read must not hold up the refresh of the page that waits for it.
    retry: false,
  });
}
