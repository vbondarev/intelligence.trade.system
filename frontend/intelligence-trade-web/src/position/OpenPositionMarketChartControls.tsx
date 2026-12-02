import { Menu } from '@mantine/core';
import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';

type FullscreenMode = 'native' | 'fallback' | null;

interface Props {
  active: boolean;
  titleId: string;
  heading: ReactNode;
  intervals: ReactNode;
  facts: ReactNode;
  children: ReactNode;
  levelsAvailable: boolean;
  allLevels: boolean;
  toggleLevels: () => void;
  preserveView: () => void;
  restoreView: () => void;
}

export function OpenPositionMarketChartControls({
  active, titleId, heading, intervals, facts, children, levelsAvailable, allLevels, toggleLevels, preserveView, restoreView,
}: Props) {
  const workspace = useRef<HTMLElement>(null);
  const toggle = useRef<HTMLButtonElement>(null);
  const menuButton = useRef<HTMLButtonElement>(null);
  const [menuOpened, setMenuOpened] = useState(false);
  const restoreLayout = useRef(restoreView);
  useLayoutEffect(() => { restoreLayout.current = restoreView; }, [restoreView]);
  const lastMode = useRef<FullscreenMode>(null);
  const requestPending = useRef(false);
  const [mode, setMode] = useState<FullscreenMode>(null);
  const menuAvailable = active && levelsAvailable;

  // Скрытие меню завершает текущий сеанс, даже если свечи вернутся автоматически.
  if (!menuAvailable && menuOpened) setMenuOpened(false);

  useEffect(() => {
    const element = workspace.current;
    if (!element) return;
    function syncFullscreen() {
      if (document.fullscreenElement === element) {
        setMode('native');
      } else {
        setMenuOpened(false);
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
      if (active) {
        const frame = requestAnimationFrame(() => toggle.current?.focus({ preventScroll: true }));
        return () => cancelAnimationFrame(frame);
      }
    }
  }, [active, mode]);

  useLayoutEffect(() => {
    if (active) return;
    if (mode === 'fallback') {
      const frame = requestAnimationFrame(() => setMode(null));
      return () => cancelAnimationFrame(frame);
    }
    if (document.fullscreenElement === workspace.current) void document.exitFullscreen().catch(() => {});
  }, [active, mode]);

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
    setMenuOpened(false);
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

  const isMenuOpen = menuAvailable && menuOpened;

  function handleKey(event: KeyboardEvent<HTMLElement>) {
    if (event.key === 'Escape' && isMenuOpen) {
      event.preventDefault();
      event.stopPropagation();
      setMenuOpened(false);
      menuButton.current?.focus();
      return;
    }
    if (mode && event.key === 'Tab' && !isMenuOpen) {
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
    if (event.key !== 'Escape' || !mode) return;
    event.preventDefault();
    event.stopPropagation();
    void changeFullscreen();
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
          <Menu opened={isMenuOpen} onChange={setMenuOpened} withinPortal={false} closeOnEscape={false}
            position="bottom-end" transitionProps={{ duration: 0 }}>
            <Menu.Target>
              <button ref={menuButton} type="button" className="button button-secondary overview-icon-button"
                aria-label="Действия графика" title="Действия графика" disabled={!levelsAvailable}>
                <span aria-hidden="true">⋯</span>
              </button>
            </Menu.Target>
            <Menu.Dropdown>
              <Menu.Item onClick={toggleLevels}>{allLevels ? 'Вернуться к свечам' : 'Показать все уровни'}</Menu.Item>
            </Menu.Dropdown>
          </Menu>
        </div>
      </header>
      {facts}
      {children}
    </section>
  );
}
