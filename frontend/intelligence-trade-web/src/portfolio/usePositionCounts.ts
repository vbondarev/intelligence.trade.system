import { useEffect, useLayoutEffect, useRef, useState } from 'react';
import { useAuth } from '../auth/authContext';
import { HttpFailure } from '../errors/httpFailure';
import { useAutoUpdates } from '../realtime/autoUpdatesContext';
import { createInvalidationScheduler, throwIfNetworkFailure } from '../realtime/invalidationScheduler';
import { useRealtimeInvalidation } from '../realtime/useRealtimeInvalidation';
import { getPositionCounts } from './portfolioApi';
import type { PositionCounts } from './portfolioTypes';

interface CountsLoad {
  accountId: string;
  sessionInstance: number;
  counts: PositionCounts;
}

const PORTFOLIO_EVENT_WINDOW_MS = 250;

/** Счётчики читаются отдельно от обязательных участников возобновления обзора. */
export function usePositionCounts(accountId: string | null, reloadToken: number) {
  const { captureSessionRead, sessionInstance } = useAuth();
  const updates = useAutoUpdates();
  const [loaded, setLoaded] = useState<CountsLoad | null>(null);
  const active = useRef<{
    accountId: string;
    invalidate: () => void;
    recover: () => void;
    refresh: () => void;
  } | null>(null);

  useLayoutEffect(() => {
    if (accountId === null) return;

    let wasLive = updates.isLive();
    let generation = 0;
    let explicitPending = false;
    let explicitRunning = false;
    let eventTimer: ReturnType<typeof setTimeout> | undefined;

    const scheduler = createInvalidationScheduler(async (signal) => {
      const explicit = explicitPending;
      explicitPending = false;
      if (!explicit && !updates.isLive()) return;

      explicitRunning = explicit;
      const requestGeneration = ++generation;
      const session = captureSessionRead();
      const canApply = () => requestGeneration === generation && !signal.aborted && session.isCurrent();
      try {
        const counts = await getPositionCounts(accountId, signal);
        if (canApply()) setLoaded({ accountId, sessionInstance, counts });
      } catch (error: unknown) {
        if (!canApply()) return;
        if (error instanceof HttpFailure) {
          if (error.status === 401) session.endSession(error.traceId);
          if (error.status === 403 || error.status === 404) setLoaded(null);
          if (error.status === 403) updates.reportAccessFailure(error);
        }
        throwIfNetworkFailure(error, signal);
      } finally {
        if (requestGeneration === generation) explicitRunning = false;
      }
    }, () => !explicitRunning, () => explicitPending);

    function clearEventWindow() {
      clearTimeout(eventTimer);
      eventTimer = undefined;
    }

    const reader = {
      accountId,
      invalidate() {
        if (eventTimer !== undefined) return;
        // Окно идёт от первого события, чтобы непрерывные обновления не откладывали чтение.
        eventTimer = setTimeout(() => {
          eventTimer = undefined;
          scheduler.invalidate();
        }, PORTFOLIO_EVENT_WINDOW_MS);
      },
      recover() {
        // Если recovery заменяет явное чтение, замена должна завершиться и на паузе.
        if (explicitRunning || explicitPending) {
          reader.refresh();
          return;
        }
        clearEventWindow();
        scheduler.recover();
      },
      refresh() {
        clearEventWindow();
        explicitPending = true;
        scheduler.cancelPending();
        scheduler.invalidate();
      },
    };
    active.current = reader;
    const unsubscribe = updates.subscribe(() => {
      const live = updates.isLive();
      if (live === wasLive) return;
      wasLive = live;
      if (live) reader.recover();
      else {
        clearEventWindow();
        if (!explicitRunning && !explicitPending) scheduler.cancelPending();
      }
    });
    return () => {
      generation += 1;
      active.current = null;
      unsubscribe();
      clearEventWindow();
      scheduler.dispose();
    };
  }, [accountId, captureSessionRead, sessionInstance, updates]);

  useEffect(() => {
    // reloadToken меняется только после ручной синхронизации всё ещё выбранного счёта.
    if (active.current?.accountId === accountId) active.current.refresh();
  }, [accountId, captureSessionRead, reloadToken, sessionInstance, updates]);

  useRealtimeInvalidation((event) => {
    const reader = active.current;
    if (!reader || reader.accountId !== accountId || !updates.isLive()) return;
    if (event.type === 'recovery') reader.recover();
    if (event.type === 'portfolio.updated' && event.exchangeAccountId === accountId) reader.invalidate();
  });

  return loaded?.accountId === accountId && loaded.sessionInstance === sessionInstance
    ? loaded.counts
    : undefined;
}
