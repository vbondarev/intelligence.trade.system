import { useLayoutEffect, type RefObject } from 'react';

/** Ограничивает высоту раскрытой панели свободным местом рядом с её якорем. */
export function useOverviewPanelPlacement(open: boolean, panelRef: RefObject<HTMLDivElement | null>) {
  useLayoutEffect(() => {
    const panel = panelRef.current;
    const anchor = panel?.offsetParent;
    if (!open || !panel || !(anchor instanceof HTMLElement)) return;

    const viewport = window.visualViewport;
    const positionPanel = () => {
      const { top, bottom } = anchor.getBoundingClientRect();
      const viewportTop = viewport?.offsetTop ?? 0;
      const viewportHeight = viewport?.height ?? document.documentElement.clientHeight;
      const roomBelow = Math.max(0, viewportTop + viewportHeight - bottom);
      const roomAbove = Math.max(0, top - viewportTop);
      const placeAbove = roomAbove > roomBelow && panel.scrollHeight > roomBelow;

      panel.dataset.placement = placeAbove ? 'above' : 'below';
      panel.style.setProperty('--overview-panel-room', `${placeAbove ? roomAbove : roomBelow}px`);
    };

    let frame: number | null = null;
    const schedulePosition = () => {
      if (frame !== null) return;
      frame = requestAnimationFrame(() => {
        frame = null;
        positionPanel();
      });
    };
    const observer = new ResizeObserver(schedulePosition);

    positionPanel();
    observer.observe(anchor);
    const main = anchor.closest('main');
    if (main) observer.observe(main);
    window.addEventListener('resize', schedulePosition);
    window.addEventListener('scroll', schedulePosition, { passive: true });
    viewport?.addEventListener('resize', schedulePosition);
    viewport?.addEventListener('scroll', schedulePosition);
    return () => {
      observer.disconnect();
      window.removeEventListener('resize', schedulePosition);
      window.removeEventListener('scroll', schedulePosition);
      viewport?.removeEventListener('resize', schedulePosition);
      viewport?.removeEventListener('scroll', schedulePosition);
      if (frame !== null) cancelAnimationFrame(frame);
    };
  }, [open, panelRef]);
}
