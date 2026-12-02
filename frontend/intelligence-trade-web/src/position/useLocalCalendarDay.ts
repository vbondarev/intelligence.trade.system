import { useSyncExternalStore } from 'react';

function readLocalDay(): number {
  const now = new Date();
  return new Date(now.getFullYear(), now.getMonth(), now.getDate()).getTime();
}

function subscribeToLocalDay(onChange: () => void): () => void {
  let timer: ReturnType<typeof setTimeout>;

  const schedule = () => {
    const now = new Date();
    const midnight = new Date(now.getFullYear(), now.getMonth(), now.getDate() + 1);
    timer = setTimeout(refresh, midnight.getTime() - now.getTime());
  };

  const refresh = () => {
    clearTimeout(timer);
    schedule();
    onChange();
  };

  schedule();
  document.addEventListener('visibilitychange', refresh);
  return () => {
    clearTimeout(timer);
    document.removeEventListener('visibilitychange', refresh);
  };
}

const subscribeInactive = () => () => undefined;
const readInactiveDay = () => 0;

/** Метки дат открытой карточки обновляются по календарю независимо от паузы данных. */
export function useLocalCalendarDay(active: boolean): number {
  return useSyncExternalStore(
    active ? subscribeToLocalDay : subscribeInactive,
    active ? readLocalDay : readInactiveDay,
  );
}
