import { useEffect, useId, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';

type FullscreenMode = 'native' | 'fallback' | null;

interface Props {
  active: boolean;
  titleId: string;
  positionId: string;
  heading: ReactNode;
  intervals: ReactNode;
  facts: ReactNode;
  children: ReactNode;
  data: ReactNode;
  preserveView: () => void;
  restoreView: () => void;
}

export function OpenPositionMarketChartControls({
  active, titleId, positionId, heading, intervals, facts, children, data, preserveView, restoreView,
}: Props) {
  const workspace = useRef<HTMLElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const dataButton = useRef<HTMLButtonElement>(null);
  const dialog = useRef<HTMLDialogElement>(null);
  const closeData = useRef<HTMLButtonElement>(null);
  const restoreLayout = useRef(restoreView);
  useLayoutEffect(() => { restoreLayout.current = restoreView; }, [restoreView]);
  const lastMode = useRef<FullscreenMode>(null);
  const requestPending = useRef(false);
  const [mode, setMode] = useState<FullscreenMode>(null);
  const dataTitle = useId();
  const returnDataFocus = useRef(false);

  useEffect(() => {
    const element = workspace.current;
    if (!element) return;
    function syncFullscreen() {
      if (document.fullscreenElement === element) {
        setMode('native');
      } else {
        setMode(current => current === 'native' ? null : current);
      }
    }
    document.addEventListener('fullscreenchange', syncFullscreen);
    return () => {
      document.removeEventListener('fullscreenchange', syncFullscreen);
      if (document.fullscreenElement === element) void document.exitFullscreen().catch(() => {});
    };
  }, []);

  useLayoutEffect(() => {
    const previous = lastMode.current;
    if (previous !== mode) restoreLayout.current();
    lastMode.current = mode;
    if (mode && active) {
      toggle.current?.focus({ preventScroll: true });
    } else if (previous) {
      returnDataFocus.current = false;
      if (dialog.current?.open) dialog.current.close();
      if (active) {
        // WebKit может ещё восстанавливать фокус закрывшегося диалога в этом кадре.
        const frame = requestAnimationFrame(() => toggle.current?.focus({ preventScroll: true }));
        return () => cancelAnimationFrame(frame);
      }
    }
  }, [active, mode]);

  useLayoutEffect(() => {
    if (active) return;
    if (dialog.current?.open) dialog.current.close();
    if (mode === 'fallback') {
      const frame = requestAnimationFrame(() => setMode(null));
      return () => cancelAnimationFrame(frame);
    }
    if (document.fullscreenElement === workspace.current) void document.exitFullscreen().catch(() => {});
  }, [active, mode]);

  useLayoutEffect(() => {
    returnDataFocus.current = false;
    if (dialog.current?.open) dialog.current.close();
  }, [positionId]);

  useLayoutEffect(() => {
    const hidden: HTMLElement[] = [];
    if (!mode || !active) return;
    for (let element: Element | null = workspace.current; element && element !== document.body; element = element.parentElement) {
      for (const sibling of element.parentElement?.children ?? []) {
        if (sibling !== element && sibling instanceof HTMLElement && !sibling.inert) {
          sibling.setAttribute('inert', '');
          hidden.push(sibling);
        }
      }
    }
    return () => { hidden.forEach(element => { element.removeAttribute('inert'); }); };
  }, [active, mode]);

  async function changeFullscreen() {
    const element = workspace.current;
    if (!element || requestPending.current) return;
    preserveView();
    if (mode === 'fallback') {
      setMode(null);
    } else if (document.fullscreenElement === element) {
      await document.exitFullscreen().catch(() => {});
    } else {
      requestPending.current = true;
      try {
        await element.requestFullscreen();
      } catch {
        if (element.isConnected && element.getClientRects().length) setMode('fallback');
      } finally {
        requestPending.current = false;
        if (document.fullscreenElement === element && (!element.isConnected || !element.getClientRects().length)) {
          await document.exitFullscreen().catch(() => {});
        }
      }
    }
  }

  function handleKey(event: KeyboardEvent<HTMLElement>) {
    if (mode && event.key === 'Tab' && !dialog.current?.open) {
      const buttons = Array.from(event.currentTarget.querySelectorAll<HTMLElement>('button:not(:disabled), a[href], [tabindex="0"]'))
        .filter(element => element.getClientRects().length > 0);
      const first = buttons[0];
      const last = buttons.at(-1);
      if (event.shiftKey && event.target === first && last) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && event.target === last && first) {
        event.preventDefault();
        first.focus();
      }
      return;
    }
    if (event.key !== 'Escape' || (!mode && !dialog.current?.open)) return;
    event.preventDefault();
    event.stopPropagation();
    if (dialog.current?.open) {
      dialog.current.close();
    } else {
      void changeFullscreen();
    }
  }

  return (
    <section
      ref={workspace}
      aria-labelledby={titleId}
      className="chart-panel open-position-chart-panel"
      data-chart-fullscreen={mode ?? undefined}
      role={mode ? 'dialog' : undefined}
      aria-modal={mode ? true : undefined}
      onKeyDownCapture={handleKey}
    >
      <header className="chart-header">
        {heading}
        <div className="open-position-chart-toolbar">
          {intervals}
          <button ref={toggle} type="button" className="button button-secondary overview-icon-button"
            aria-label={mode ? 'Выйти из полного экрана' : 'На весь экран'}
            title={mode ? 'Выйти из полного экрана' : 'На весь экран'}
            aria-pressed={mode !== null}
            onClick={() => void changeFullscreen()}>
            <svg aria-hidden="true" width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
              <path d={mode ? 'M4 9h5V4m11 5h-5V4M4 15h5v5m11-5h-5v5' : 'M9 4H4v5m11-5h5v5M4 15v5h5m11-5v5h-5'} />
            </svg>
          </button>
        </div>
      </header>
      {facts}
      {children}
      <button ref={dataButton} type="button" className="button button-secondary" onClick={() => {
        returnDataFocus.current = true;
        dialog.current?.showModal();
        closeData.current?.focus();
      }}>Данные свечей</button>
      <dialog ref={dialog} className="chart-data open-position-chart-data" aria-labelledby={dataTitle}
        onClose={() => { if (active && returnDataFocus.current && !dialog.current?.open) dataButton.current?.focus(); }}>
        <header className="open-position-chart-toolbar">
          <h3 id={dataTitle}>Данные свечей</h3>
          <button ref={closeData} type="button" className="button button-secondary" onClick={() => dialog.current?.close()}>Закрыть</button>
        </header>
        {data}
      </dialog>
    </section>
  );
}
