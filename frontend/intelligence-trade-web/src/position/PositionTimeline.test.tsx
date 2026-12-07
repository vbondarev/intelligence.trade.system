import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { SessionReadContext } from '../auth/authTypes';
import { createAutoUpdates } from '../realtime/autoUpdates';
import { AutoUpdatesContext } from '../realtime/autoUpdatesContext';
import { jsonResponse, mockFetch, type RecordedRequest, type RouteHandler } from '../test/fetchMock';
import {
  CLOSED_POSITION_CHANGE,
  INCREASED_POSITION_CHANGE,
  NEW_POSITION_CHANGE,
  POSITION_ID,
  TIMELINE_EVALUATION,
  TIMELINE_MONITORING,
  TIMELINE_RECOMMENDATION,
  continuationTimelinePage,
  emptyTimelinePage,
  firstTimelinePage,
  positionChangeItem,
  timelinePageFixture,
  timelineEvaluationItem,
  timelineRecommendationItem,
  timelineSnapshotFixture,
} from '../test/positionFixtures';
import { PositionTimeline } from './PositionTimeline';
import { emitRealtime } from '../test/realtimeTestDriver';

vi.mock('../realtime/useRealtimeInvalidation', async () => {
  const { useEffect, useRef } = await import('react');
  const { addRealtimeListener, removeRealtimeListener } = await import('../test/realtimeTestDriver');
  return { useRealtimeInvalidation: (listener: Parameters<typeof addRealtimeListener>[0]) => {
    const latest = useRef(listener);
    useEffect(() => { latest.current = listener; }, [listener]);
    useEffect(() => {
      const handler: typeof listener = (event) => latest.current(event);
      addRealtimeListener(handler);
      return () => removeRealtimeListener(handler);
    }, []);
  } };
});
import type { PositionAssessment, PositionTimelinePage } from './positionTypes';

const UNFILTERED_URL = `/bff/me/positions/${POSITION_ID}/timeline?pageSize=25`;
const BASE = `${UNFILTERED_URL}&type=positionChange&type=evaluation&type=recommendation&type=monitoring`;
const FIRST_CURSOR = 'cursor+page/2==';
const timelineRequestUrl = (query: string) => `${UNFILTERED_URL}${query}`;
const cursorQuery = (cursor: string) => `&cursor=${encodeURIComponent(cursor)}`;
const MORE_URL = `${BASE}${cursorQuery(FIRST_CURSOR)}`;
const WITHOUT_POSITION_CHANGES_URL = timelineRequestUrl('&type=evaluation&type=recommendation&type=monitoring');
const EVALUATIONS_AND_MONITORING_URL = timelineRequestUrl('&type=evaluation&type=monitoring');
const EVALUATIONS_ONLY_URL = timelineRequestUrl('&type=evaluation');

function problem(status: number, code: string): Response {
  return new Response(
    JSON.stringify({ title: 'Server title must not be shown', detail: 'secret detail', status, code, traceId: '00-trace-09' }),
    { status, headers: { 'Content-Type': 'application/problem+json' } },
  );
}

function deferred<T>(): { promise: Promise<T>; resolve: (value: T) => void } {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>((settle) => {
    resolve = settle;
  });
  return { promise, resolve };
}

/** Отвечает по очереди; последний ответ повторяется для последующих запросов. */
function sequence(...handlers: RouteHandler[]): RouteHandler {
  let index = 0;
  return (init) => {
    const handler = handlers[Math.min(index, handlers.length - 1)];
    index += 1;
    return handler!(init);
  };
}

const page = (body: PositionTimelinePage): RouteHandler => () => jsonResponse(body);

function renderTimeline(
  routes: Record<string, RouteHandler>,
  updates = createAutoUpdates(),
  captureSessionRead?: () => SessionReadContext,
) {
  const requests = mockFetch(routes);
  const onLogin = vi.fn();
  const view = render(
    <AutoUpdatesContext.Provider value={updates}>
      <PositionTimeline positionId={POSITION_ID} settlementAsset="USDT" onLogin={onLogin} captureSessionRead={captureSessionRead} />
    </AutoUpdatesContext.Provider>,
  );
  return { requests, onLogin, view };
}

function renderTimelineTab(routes: Record<string, RouteHandler>, updates = createAutoUpdates()) {
  const requests = mockFetch(routes);
  const onLogin = vi.fn();
  const panel = (active: boolean, latestAssessment?: Pick<PositionAssessment, 'id' | 'evaluatedAt'>) => (
    <AutoUpdatesContext.Provider value={updates}>
      <div hidden={!active}>
        <PositionTimeline
          positionId={POSITION_ID}
          settlementAsset="USDT"
          onLogin={onLogin}
          presentation={{ active, latestAssessment }}
        />
      </div>
    </AutoUpdatesContext.Provider>
  );
  const view = render(panel(false));
  return { requests, show: (active: boolean, latestAssessment?: Pick<PositionAssessment, 'id' | 'evaluatedAt'>) =>
    view.rerender(panel(active, latestAssessment)) };
}

const toggle = () => screen.getByRole('button', { name: 'История позиции' });
const events = () => within(screen.getByRole('list', { name: 'События истории позиции' })).getAllByRole('article');
const summaries = () => events().map((article) => within(article).getByRole('heading', { level: 3 }).textContent);
const findEvents = async (count: number) => {
  await waitFor(() => expect(screen.queryAllByRole('article')).toHaveLength(count));
  return events();
};
const settle = () => act(() => new Promise((resolve) => setTimeout(resolve, 0)));
const requestUrls = (requests: RecordedRequest[]) => requests.map((request) => request.url);
const filter = (name: string) => screen.getByRole('checkbox', { name });

afterEach(() => {
  vi.clearAllMocks();
});

describe('PositionTimeline in the overview tab', () => {
  it('loads only when activated, reuses cached pages and refreshes once after hidden invalidations', async () => {
    const { show, requests } = renderTimelineTab({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: page(continuationTimelinePage()),
    });
    const user = userEvent.setup();
    await settle();
    expect(requests).toHaveLength(0);

    show(true);
    await findEvents(3);
    expect(screen.queryByRole('button', { name: 'История позиции' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(5);
    show(false);
    show(true);
    await findEvents(5);
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);

    show(false);
    act(() => {
      emitRealtime({ type: 'position.updated', positionId: POSITION_ID });
      emitRealtime({ type: 'evaluation.updated', positionId: POSITION_ID });
      emitRealtime({ type: 'recovery' });
    });
    await settle();
    expect(requests).toHaveLength(2);

    show(true);
    await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL, BASE]);
    expect(requests.every((request) => (request.init?.method ?? 'GET') === 'GET')).toBe(true);
  });

  it('aborts the pending first read when hidden and restarts it on a paused screen only upon activation', async () => {
    const response = deferred<Response>();
    const updates = createAutoUpdates();
    await updates.toggle();
    const { show, requests } = renderTimelineTab({
      [BASE]: sequence(() => response.promise, page(firstTimelinePage())),
    }, updates);

    show(true);
    await waitFor(() => expect(requests).toHaveLength(1));
    show(false);
    await waitFor(() => expect(requests[0]?.init?.signal?.aborted).toBe(true));
    response.resolve(jsonResponse(continuationTimelinePage()));
    await settle();
    expect(requests).toHaveLength(1);
    expect(updates.getSnapshot().mode).toBe('paused');

    show(true);
    await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
  });

  it('cancels a resume read when leaving the tab and keeps the cached continuation', async () => {
    const response = deferred<Response>();
    const updates = createAutoUpdates();
    const { show, requests } = renderTimelineTab({
      [BASE]: sequence(page(firstTimelinePage()), () => response.promise),
      [MORE_URL]: page(continuationTimelinePage()),
    }, updates);
    show(true);
    await findEvents(3);
    act(() => { updates.toggle(); });
    act(() => { updates.toggle(); });
    await waitFor(() => expect(requests).toHaveLength(2));
    expect(updates.getSnapshot().mode).toBe('resuming');

    show(false);
    expect(updates.getSnapshot().mode).toBe('paused');
    expect(requests[1]?.init?.signal?.aborted).toBe(true);
    response.resolve(jsonResponse(emptyTimelinePage()));
    await settle();
    show(true);
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(5);
    expect(requestUrls(requests)).toEqual([BASE, BASE, MORE_URL]);
  });

  it('expands a single row by keyboard and shows only changed snapshot fields', async () => {
    const { show } = renderTimelineTab({ [BASE]: page(firstTimelinePage()) });
    const user = userEvent.setup();
    show(true);
    const articles = await findEvents(3);
    const change = within(articles[2]!).getByRole('button');
    const recommendation = within(articles[0]!).getByRole('button');
    expect(change).toHaveAttribute('aria-expanded', 'false');
    const panel = document.getElementById(change.getAttribute('aria-controls')!);
    expect(panel).not.toBeVisible();

    change.focus();
    await user.keyboard('{Enter}');
    expect(change).toHaveFocus();
    expect(panel).toBeVisible();
    const table = within(articles[2]!).getByRole('table', { name: 'Изменившиеся параметры позиции' });
    const size = within(table).getByRole('row', { name: /Размер/ });
    expect(within(size).getAllByRole('cell').map((cell) => cell.textContent)).toEqual(['0,3', '0,1']);
    expect(within(table).queryByRole('row', { name: /Средняя цена входа/ })).not.toBeInTheDocument();

    await user.click(recommendation);
    expect(change).toHaveAttribute('aria-expanded', 'false');
    expect(recommendation).toHaveAttribute('aria-expanded', 'true');
    await user.click(recommendation);
    expect(recommendation).toHaveAttribute('aria-expanded', 'false');
  });

  it('groups by local day across pages, keeps event order and preserves an expanded row', async () => {
    const latest = timelineRecommendationItem(new Date(2026, 9, 12, 0, 25).toISOString());
    const sameDay = timelineEvaluationItem(new Date(2026, 9, 12, 0, 5).toISOString());
    const previousDay = { ...INCREASED_POSITION_CHANGE, occurredAt: new Date(2026, 9, 11, 23, 55).toISOString() };
    const { show, requests } = renderTimelineTab({
      [BASE]: page(timelinePageFixture([latest], FIRST_CURSOR)),
      [MORE_URL]: page(timelinePageFixture([latest, sameDay, previousDay])),
    });
    const user = userEvent.setup();
    show(true);
    const [firstEvent] = await findEvents(1);
    const trigger = within(firstEvent!).getByRole('button', { name: /Наблюдать.*Рекомендация/ });
    expect(firstEvent!.querySelector('time')).toHaveTextContent('00:25');
    expect(firstEvent!.querySelector('time')).toHaveAttribute('datetime', latest.occurredAt);
    expect(screen.getByRole('heading', { name: /12 октября 2026/ })).toBeVisible();
    await user.click(trigger);
    await user.click(screen.getByRole('button', { name: 'Показать ещё' }));

    const articles = await findEvents(3);
    expect(articles[0]).toBe(firstEvent);
    expect(trigger).toHaveAttribute('aria-expanded', 'true');
    expect(articles.map((entry) => entry.querySelector('time')?.textContent)).toEqual(['00:25', '00:05', '23:55']);
    const currentDay = screen.getByRole('list', { name: /12 октября 2026/ });
    const olderDay = screen.getByRole('list', { name: /11 октября 2026/ });
    expect(within(currentDay).getAllByRole('article')).toEqual(articles.slice(0, 2));
    expect(within(olderDay).getAllByRole('article')).toEqual(articles.slice(2));
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);
  });

  it('uses the exact associated assessment when available and updates a disclosed recommendation after pagination', async () => {
    const assessmentTime = '2026-10-12T07:15:00Z';
    const assessment = timelineEvaluationItem(assessmentTime);
    const { show, requests } = renderTimelineTab({
      [BASE]: page(timelinePageFixture([TIMELINE_RECOMMENDATION], FIRST_CURSOR)),
      [MORE_URL]: page(timelinePageFixture([assessment])),
    });
    const user = userEvent.setup();
    show(true, { id: 'unrelated-assessment', evaluatedAt: TIMELINE_RECOMMENDATION.occurredAt });
    const article = (await findEvents(1))[0]!;
    await user.click(within(article).getByRole('button'));
    const panel = article.querySelector('.position-timeline-body')!;
    expect(panel.firstElementChild).toHaveTextContent('Причины');
    expect(within(article).getByText('Связанная оценка').parentElement).toBe(panel.querySelector('dl > div:first-child'));
    expect(within(article).getByText('Время связанной оценки недоступно')).toBeVisible();
    expect(requestUrls(requests)).toEqual([BASE]);

    show(true, { id: TIMELINE_RECOMMENDATION.recommendation!.assessmentId, evaluatedAt: assessmentTime });
    expect(article.querySelector(`time[datetime="${assessmentTime}"]`)).toBeVisible();
    show(true);
    expect(within(article).getByText('Время связанной оценки недоступно')).toBeVisible();

    await user.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(2);
    expect(article.querySelector(`time[datetime="${assessmentTime}"]`)).toBeVisible();
    expect(within(article).getByRole('button')).toHaveAttribute('aria-expanded', 'true');
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);
  });

  it('называет изменённые Stop Loss / Take Profit и ставит таблицу перед объяснением', async () => {
    const before = timelineSnapshotFixture({ stopLoss: 55_000, takeProfit: 65_000 });
    const updated = positionChangeItem('2026-10-12T09:00:00Z', {
      sequence: 22, kind: 'updated', before, after: { ...before, stopLoss: 56_000, takeProfit: 66_000 },
    });
    const { show } = renderTimelineTab({ [BASE]: page(timelinePageFixture([updated])) });
    show(true);
    const [article] = await findEvents(1);
    const trigger = within(article!).getByRole('button', { name: /Take Profit и Stop Loss.*Изменение позиции/ });
    expect(trigger.querySelector('time')).toHaveAttribute('datetime', updated.occurredAt);
    await userEvent.click(trigger);
    const body = article!.querySelector('.position-timeline-body')!;
    const table = within(article!).getByRole('table', { name: 'Изменившиеся параметры позиции' });
    expect(body.firstElementChild).toBe(table);
    expect(within(table).getAllByRole('row')).toHaveLength(3);
    expect(within(table).getByRole('row', { name: /Stop Loss/ })).toHaveTextContent(/55\s000.*56\s000/);
    expect(within(table).getByRole('row', { name: /Take Profit/ })).toHaveTextContent(/65\s000.*66\s000/);
    expect(within(article!).getByText('Причина')).toBeVisible();
    expect(body.lastElementChild).toHaveTextContent('не является подтверждённым ордером');
  });

  it('показывает первое сохранённое состояние и «После» при утрате before', async () => {
    const updated = positionChangeItem('2026-10-12T09:00:00Z', { sequence: 12, kind: 'updated', before: null });
    const { show } = renderTimelineTab({ [BASE]: page(timelinePageFixture([updated, NEW_POSITION_CHANGE])) });
    show(true);
    const [latest, first] = await findEvents(2);
    await userEvent.click(within(first!).getByRole('button', { name: /Позиция обнаружена/ }));
    expect(within(first!).getByRole('heading', { name: 'Первое сохранённое состояние' })).toBeVisible();
    await userEvent.click(within(latest!).getByRole('button', { name: /Позиция обновлена/ }));
    expect(within(latest!).getByRole('heading', { name: 'После' })).toBeVisible();
    expect(within(latest!).getByText('Предыдущее состояние не сохранено.')).toBeVisible();
    expect(within(latest!).queryByRole('table')).not.toBeInTheDocument();
  });

  it('показывает итог оценки и ограничения риска перед рынком и сохранённой версией', async () => {
    const original = timelineEvaluationItem('2026-10-12T09:00:00Z');
    if (original.type !== 'evaluation') throw new Error('Ожидался fixture оценки');
    const risk = {
      ...original, evaluation: {
        ...original.evaluation, portfolioRiskDecision: 'blocked' as const, isLegacy: true,
        dataQuality: { ...original.evaluation.dataQuality, market: 'partial' as const, safetyState: 'blocked' as const },
      },
    };
    const { show } = renderTimelineTab({ [BASE]: page(timelinePageFixture([risk])) });
    show(true);
    const [event] = await findEvents(1);
    await userEvent.click(within(event!).getByRole('button'));
    const state = within(event!).getByRole('list', { name: 'Качество входных данных исторической оценки' });
    const details = within(state).getAllByRole('listitem');
    expect(details[0]).toHaveTextContent(/^Итог:/);
    expect(details[1]).toHaveTextContent(/^Безопасность:/);
    expect(details[2]).toHaveClass('data-state-warning');
    expect(details[3]).toHaveTextContent(/^Рынок:/);
    expect(details[4]).toHaveTextContent(/^Портфель:/);
    expect(within(event!).getByText('Действительна до').nextElementSibling?.querySelector('time'))
      .toHaveAttribute('datetime', risk.evaluation.validUntil);
    expect(within(event!).getByText('Оценка сохранена в устаревшем формате')).toBeVisible();
    expect(within(event!).queryByText(/утратила временную валидность/)).not.toBeInTheDocument();
  });

  it('повторно объявляет пустой фильтр через одну живую область, не смещая фокус', async () => {
    const { show, requests } = renderTimelineTab({
      [BASE]: page(timelinePageFixture([TIMELINE_EVALUATION], FIRST_CURSOR)),
      [WITHOUT_POSITION_CHANGES_URL]: page(emptyTimelinePage()),
    });
    show(true);
    await findEvents(1);
    const user = userEvent.setup();
    const option = filter('Изменения позиции');
    const status = screen.getByRole('status');
    for (let attempt = 0; attempt < 2; attempt++) {
      await user.click(option);
      await waitFor(() => expect(status).toHaveTextContent('Событий выбранных типов нет.'));
      expect(screen.getAllByRole('status')).toEqual([status]);
      expect(status).toBeVisible();
      expect(option).toHaveFocus();
      await user.click(option);
      await findEvents(1);
      expect(status).toBeEmptyDOMElement();
    }
    expect(requestUrls(requests)).toEqual([BASE, WITHOUT_POSITION_CHANGES_URL, BASE, WITHOUT_POSITION_CHANGES_URL, BASE]);
  });
});

describe('PositionTimeline lazy loading', () => {
  it('renders a collapsed block and does not request history on mount', async () => {
    const { requests } = renderTimeline({ [BASE]: page(firstTimelinePage()) });

    expect(screen.getByRole('region', { name: 'История позиции' })).toBeVisible();
    expect(toggle()).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('group', { name: 'Типы событий' })).not.toBeInTheDocument();
    await settle();
    expect(requests).toHaveLength(0);
  });

  it('requests the first page once on the first open and shows all three event types newest-first', async () => {
    const response = deferred<Response>();
    const { requests } = renderTimeline({ [BASE]: () => response.promise });

    await userEvent.click(toggle());

    expect(toggle()).toHaveAttribute('aria-expanded', 'true');
    expect(screen.getByRole('status')).toHaveTextContent('Загружаем историю…');
    response.resolve(jsonResponse(firstTimelinePage()));

    const articles = await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE]);
    expect(requests[0]?.init?.method).toBeUndefined();
    expect(within(articles[0]!).getByRole('heading', { level: 3 })).toHaveTextContent('Наблюдать');
    expect(within(articles[0]!).getByText('Рекомендация')).toBeVisible();
    expect(within(articles[1]!).getByRole('heading', { level: 3 })).toHaveTextContent(
      'Данные: устаревшие. Увеличение риска заблокировано.',
    );
    expect(within(articles[2]!).getByRole('heading', { level: 3 })).toHaveTextContent(/Размер позиции уменьшился: 0,3\s→\s0,1/);
    expect(within(articles[2]!).getByText('Изменение позиции')).toBeVisible();
    expect(articles[0]!.querySelector('time')).toHaveAttribute('dateTime', TIMELINE_RECOMMENDATION.occurredAt);
    expect(screen.getByRole('status')).toHaveTextContent('');
  });

  it('keeps the loaded history when the block is closed and reopened without a new request', async () => {
    const { requests } = renderTimeline({ [BASE]: page(firstTimelinePage()) });
    await userEvent.click(toggle());
    await findEvents(3);

    await userEvent.click(toggle());
    expect(toggle()).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('list', { name: 'События истории позиции' })).not.toBeInTheDocument();

    await userEvent.click(toggle());
    expect(await findEvents(3)).toHaveLength(3);
    expect(requests).toHaveLength(1);
  });

  it('opens and closes by keyboard and links the toggle to the controlled content', async () => {
    renderTimeline({ [BASE]: page(firstTimelinePage()) });
    const user = userEvent.setup();

    await user.tab();
    expect(toggle()).toHaveFocus();
    await user.keyboard('{Enter}');
    await findEvents(3);

    const contentId = toggle().getAttribute('aria-controls');
    expect(contentId).toBeTruthy();
    expect(document.getElementById(contentId!)).toContainElement(screen.getByRole('list', { name: 'События истории позиции' }));

    await user.keyboard(' ');
    expect(toggle()).toHaveAttribute('aria-expanded', 'false');
  });

  it('cancels the request and ignores its response when unmounted', async () => {
    const response = deferred<Response>();
    const { requests, view } = renderTimeline({ [BASE]: () => response.promise });
    await userEvent.click(toggle());

    view.unmount();
    response.resolve(jsonResponse(firstTimelinePage()));
    await settle();

    expect((requests[0]?.init?.signal as AbortSignal).aborted).toBe(true);
  });

  it('only reads history: no evaluation, sync or other requests', async () => {
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: page(continuationTimelinePage()),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(5);
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    await settle();

    expect(requests.every((request) => request.url.startsWith(`/bff/me/positions/${POSITION_ID}/timeline?`))).toBe(true);
    expect(requests.every((request) => (request.init?.method ?? 'GET') === 'GET')).toBe(true);
  });
});

describe('PositionTimeline event details', () => {
  async function openDetails(article: HTMLElement) {
    await userEvent.click(within(article).getByText('Подробности'));
  }

  it('expands a position change with before and after snapshots and the observation disclaimer', async () => {
    renderTimeline({ [BASE]: page(firstTimelinePage(null)) });
    await userEvent.click(toggle());
    const reduced = (await findEvents(3))[2]!;

    expect(within(reduced).getByText('Номер изменения')).not.toBeVisible();
    await openDetails(reduced);

    expect(
      within(reduced).getByText(
        'Изменение зафиксировано по наблюдению позиции и не является подтверждённым ордером или исполнением.',
      ),
    ).toBeVisible();
    const beforeRows = within(reduced).getByLabelText('Состояние до изменения');
    const afterRows = within(reduced).getByLabelText('Состояние после изменения');
    expect(within(beforeRows).getByText('Размер').nextElementSibling).toHaveTextContent('0,3');
    expect(within(afterRows).getByText('Размер').nextElementSibling).toHaveTextContent('0,1');
    expect(within(afterRows).getByText('Нереализованный PnL').nextElementSibling).toHaveTextContent(/−15,5\sUSDT/);
    expect(within(reduced).getByText('Номер изменения').nextElementSibling).toHaveTextContent('3');
  });

  it('shows a missing previous state instead of reconstructing it', async () => {
    renderTimeline({ [BASE]: page(continuationTimelinePage()) });
    await userEvent.click(toggle());
    const created = (await findEvents(2))[1]!;
    await openDetails(created);

    expect(within(created).getByRole('heading', { level: 3 })).toHaveTextContent('Позиция обнаружена');
    expect(within(created).getByText('Предыдущее состояние не сохранено.')).toBeVisible();
    expect(within(created).queryByLabelText('Состояние до изменения')).not.toBeInTheDocument();
  });

  it('keeps null snapshot values as a dash instead of zeros', async () => {
    renderTimeline({ [BASE]: page(timelinePageFixture([CLOSED_POSITION_CHANGE])) });
    await userEvent.click(toggle());
    const closed = (await findEvents(1))[0]!;
    await openDetails(closed);

    const afterRows = within(closed).getByLabelText('Состояние после изменения');
    for (const label of ['Средняя цена входа', 'Стоимость', 'Нереализованный PnL', 'Плечо', 'Цена ликвидации']) {
      expect(within(afterRows).getByText(label).nextElementSibling).toHaveTextContent('—');
    }
    expect(within(afterRows).getByText('Размер').nextElementSibling).toHaveTextContent('0');
    expect(within(closed).getByText('Состояние после изменения', { selector: 'dt' }).nextElementSibling).toHaveTextContent(
      'Закрыта',
    );
  });

  it('shows the historical evaluation with its quality and reasons without an expiry warning', async () => {
    renderTimeline({ [BASE]: page(timelinePageFixture([TIMELINE_EVALUATION])) });
    await userEvent.click(toggle());
    const evaluation = (await findEvents(1))[0]!;
    await openDetails(evaluation);

    expect(within(evaluation).getByText('assessment-v1')).toBeVisible();
    const quality = within(evaluation).getByRole('list', { name: 'Качество входных данных исторической оценки' });
    expect(within(quality).getByText(/^Портфель:/)).toBeVisible();
    const reasons = within(evaluation).getByRole('list', { name: 'Причины исторической оценки' });
    expect(within(reasons).getByText('futureReasonCode')).toBeVisible();
    expect(evaluation).not.toHaveTextContent(/истекл|устарела/i);
  });

  it('shows recommendation confidence as a fraction and missing priority as a dash', async () => {
    const withConfidence = timelineRecommendationItem('2026-10-12T08:00:00Z', {
      id: 'c0000000-0000-4000-8000-000000000002',
      confidence: 0.65,
      priority: 'high',
      action: 'hold',
      status: 'active',
    });
    renderTimeline({ [BASE]: page(timelinePageFixture([withConfidence, TIMELINE_RECOMMENDATION])) });
    await userEvent.click(toggle());
    const [current, previous] = await findEvents(2);
    await openDetails(current!);
    await openDetails(previous!);

    expect(within(current!).getByText('Уверенность').nextElementSibling).toHaveTextContent(/^65\s%$/);
    expect(within(current!).getByText('Приоритет').nextElementSibling).not.toHaveTextContent('—');
    expect(within(previous!).getByText('Уверенность').nextElementSibling).toHaveTextContent('—');
    expect(within(previous!).getByText('Приоритет').nextElementSibling).toHaveTextContent('—');
    expect(within(previous!).getByText('Текущий сохранённый статус записи')).toBeVisible();
    expect(within(previous!).getByText('Оценка-основание').nextElementSibling).toHaveTextContent(
      TIMELINE_EVALUATION.evaluation!.id,
    );
  });
});

describe('PositionTimeline pagination', () => {
  it('shows «Показать ещё» only while the API reports more events and appends the continuation', async () => {
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: page(continuationTimelinePage()),
    });
    await userEvent.click(toggle());
    await findEvents(3);

    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));

    const articles = await findEvents(5);
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);
    expect(within(articles[3]!).getByRole('heading', { level: 3 })).toHaveTextContent(/Размер позиции увеличился/);
    expect(within(articles[4]!).getByRole('heading', { level: 3 })).toHaveTextContent('Позиция обнаружена');
    expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
  });

  it('does not show «Показать ещё» on the last page', async () => {
    renderTimeline({ [BASE]: page(firstTimelinePage(null)) });
    await userEvent.click(toggle());
    await findEvents(3);

    expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
  });

  it.each(['Обновить', 'фильтр'] as const)(
    'сохраняет клавиатурный фокус на «%s» при загрузке и повторе продолжения',
    async (focusAfterRetry) => {
      const user = userEvent.setup();
      const failure = deferred<Response>();
      const continuation = deferred<Response>();
      const { requests } = renderTimeline({
        [BASE]: page(firstTimelinePage()),
        [MORE_URL]: sequence(() => failure.promise, () => continuation.promise),
      });
      await user.click(toggle());
      await findEvents(3);

      const refresh = screen.getByRole('button', { name: 'Обновить' });
      const more = screen.getByRole('button', { name: 'Показать ещё' });
      more.focus();
      await user.keyboard('{Enter}');
      expect(more).not.toBeInTheDocument();
      expect(refresh).toHaveFocus();

      await act(async () => failure.resolve(problem(503, 'service_unavailable')));
      const alert = await screen.findByRole('alert');
      const retry = within(alert).getByRole('button', { name: 'Повторить загрузку продолжения' });
      expect(events()).toHaveLength(3);
      expect(refresh).toHaveFocus();

      retry.focus();
      await user.keyboard('{Enter}');
      expect(retry).not.toBeInTheDocument();
      expect(refresh).toHaveFocus();

      const firstFilter = screen.getAllByRole('checkbox')[0]!;
      if (focusAfterRetry === 'фильтр') {
        await user.tab();
        expect(firstFilter).toHaveFocus();
      }
      await act(async () => continuation.resolve(jsonResponse(continuationTimelinePage())));
      await findEvents(5);
      expect(requestUrls(requests)).toEqual([BASE, MORE_URL, MORE_URL]);
      expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
      expect(focusAfterRetry === 'фильтр' ? firstFilter : refresh).toHaveFocus();
    },
  );

  it('sends a single continuation request on a repeated click', async () => {
    const response = deferred<Response>();
    const { requests } = renderTimeline({ [BASE]: page(firstTimelinePage()), [MORE_URL]: () => response.promise });
    await userEvent.click(toggle());
    await findEvents(3);

    const more = screen.getByRole('button', { name: 'Показать ещё' });
    fireEvent.click(more);
    fireEvent.click(more);
    expect(screen.getByRole('status')).toHaveTextContent('Загружаем продолжение истории…');
    response.resolve(jsonResponse(continuationTimelinePage()));
    await findEvents(5);

    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);
  });

  it.each([
    [500, 'internal_error', 'Не удалось загрузить продолжение истории. Повторите попытку позже.'],
    [503, 'service_unavailable', 'Сервис временно недоступен. Повторите попытку позже.'],
  ])('сохраняет события и повторяет тот же cursor при ошибке %s', async (status, code, message) => {
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: sequence(() => problem(status, code), page(continuationTimelinePage())),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(message);
    expect(alert).toHaveTextContent('Ранее загруженные события сохранены.');
    expect(alert).toHaveTextContent('Код диагностики: 00-trace-09');
    expect(alert).not.toHaveTextContent('secret detail');
    expect(events()).toHaveLength(3);

    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить загрузку продолжения' }));

    await findEvents(5);
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL, MORE_URL]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it.each([403, 404])('скрывает события и подпись о сохранении при отказе %s на продолжении', async (status) => {
    renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: () => new Response(null, { status }),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));

    expect(await screen.findByRole('alert')).not.toHaveTextContent('Ранее загруженные события сохранены');
    expect(screen.queryByRole('list', { name: 'События истории позиции' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Повторить загрузку продолжения' })).not.toBeInTheDocument();
  });

  it.each(['прямой', 'плановый'])('завершает индикатор истории после старого отказа: %s GET', async (kind) => {
    let epoch = 0;
    const capture = () => {
      const captured = epoch;
      return { isCurrent: () => captured === epoch, endSession: vi.fn() };
    };
    const updates = createAutoUpdates(capture);
    const check = vi.fn();
    updates.setAccessCheck(check);
    const pending = deferred<Response>();
    const direct = kind === 'прямой';
    const { requests } = renderTimeline({
      [BASE]: direct ? page(firstTimelinePage()) : sequence(() => pending.promise, page(firstTimelinePage())),
      [MORE_URL]: sequence(() => pending.promise, page(continuationTimelinePage(null))),
    }, updates, capture);
    await userEvent.click(toggle());
    if (direct) {
      await findEvents(3);
      await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    }
    expect(requestUrls(requests)).toEqual(direct ? [BASE, MORE_URL] : [BASE]);
    epoch += 1;
    await act(async () => pending.resolve(new Response(null, { status: 403 })));
    expect(check).not.toHaveBeenCalled();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();

    if (direct) {
      expect(events()).toHaveLength(3);
      await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
      await findEvents(5);
      expect(requestUrls(requests)).toEqual([BASE, MORE_URL, MORE_URL]);
    } else {
      expect(screen.queryByText('Загружаем историю…')).not.toBeInTheDocument();
      await userEvent.click(screen.getByRole('button', { name: /^Обновить$/ }));
      await findEvents(3);
      expect(requestUrls(requests)).toEqual([BASE, BASE]);
    }
  });

  it('не снимает индикатор нового запроса при запоздалом отказе старого', async () => {
    let epoch = 0;
    const capture = () => {
      const captured = epoch;
      return { isCurrent: () => captured === epoch, endSession: vi.fn() };
    };
    const updates = createAutoUpdates(capture);
    const check = vi.fn();
    updates.setAccessCheck(check);
    const earlier = deferred<Response>();
    const later = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: () => earlier.promise,
      [WITHOUT_POSITION_CHANGES_URL]: () => later.promise,
    }, updates, capture);

    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    epoch += 1;
    await userEvent.click(filter('Изменения позиции'));
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL, WITHOUT_POSITION_CHANGES_URL]);
    await act(async () => earlier.resolve(new Response(null, { status: 403 })));

    expect(screen.getAllByText('Загружаем историю…').length).toBeGreaterThan(0);
    expect(check).not.toHaveBeenCalled();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    await act(async () => later.resolve(jsonResponse(firstTimelinePage())));
    await findEvents(3);
    expect(screen.queryByText('Загружаем историю…')).not.toBeInTheDocument();
  });

  it('does not repeat a continuation that returns the same cursor', async () => {
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: page(continuationTimelinePage(FIRST_CURSOR)),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Получено некорректное продолжение истории. Обновите историю.');
    expect(within(screen.getByRole('alert')).queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
    expect(events()).toHaveLength(3);
    expect(requests).toHaveLength(2);
  });
});

describe('PositionTimeline filters', () => {
  it('shows grouped monitoring changes and reloads after an evaluation invalidation', async () => {
    const { requests } = renderTimeline({
      [BASE]: sequence(page(emptyTimelinePage()), page(timelinePageFixture([TIMELINE_MONITORING]))),
    });
    await userEvent.click(toggle());
    expect(await screen.findByText('В истории позиции пока нет событий.')).toBeVisible();

    await act(async () => emitRealtime({ type: 'evaluation.updated', positionId: POSITION_ID }));
    await findEvents(1);
    expect(filter('События сопровождения')).toBeChecked();
    const event = events()[0]!;
    expect(within(event).getByText('Событие сопровождения')).toBeVisible();
    await userEvent.click(within(event).getByText('Подробности'));
    const changes = within(event).getByRole('table', { name: 'Изменения сопровождения' });
    expect(within(changes).getByRole('row', { name: /Открытый интерес.*Нейтральное изменение.*Рост.*2,00 %/ })).toBeVisible();
    expect(within(changes).getByRole('row', { name: /Ставка финансирования.*0,2 % за 240 мин/ })).toBeVisible();
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
  });

  it('requests only the selected types and keeps at least one type selected', async () => {
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [WITHOUT_POSITION_CHANGES_URL]: page(timelinePageFixture([TIMELINE_RECOMMENDATION, TIMELINE_EVALUATION])),
      [EVALUATIONS_AND_MONITORING_URL]: page(timelinePageFixture([TIMELINE_EVALUATION])),
      [EVALUATIONS_ONLY_URL]: page(timelinePageFixture([TIMELINE_EVALUATION])),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    expect(screen.getByRole('group', { name: 'Типы событий' })).toHaveAccessibleDescription(
      'Должен быть выбран хотя бы один тип событий.',
    );

    await userEvent.click(filter('Изменения позиции'));
    await findEvents(2);
    await userEvent.click(filter('Рекомендации'));
    await findEvents(1);
    await userEvent.click(filter('События сопровождения'));
    await findEvents(1);

    expect(requestUrls(requests)).toEqual([BASE, WITHOUT_POSITION_CHANGES_URL, EVALUATIONS_AND_MONITORING_URL, EVALUATIONS_ONLY_URL]);
    expect(filter('Оценки')).toBeChecked();
    expect(filter('Оценки')).toBeDisabled();
    expect(filter('Изменения позиции')).toBeEnabled();

    await userEvent.click(filter('Оценки'));
    expect(requests).toHaveLength(4);
    expect(filter('Оценки')).toBeChecked();
  });

  it('resets pagination when the filter changes and continues with the new cursor', async () => {
    const filteredCursor = 'evaluations/2';
    const filteredMoreUrl = `${WITHOUT_POSITION_CHANGES_URL}${cursorQuery(filteredCursor)}`;
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: page(continuationTimelinePage(null)),
      [WITHOUT_POSITION_CHANGES_URL]: page(timelinePageFixture([TIMELINE_RECOMMENDATION], filteredCursor)),
      [filteredMoreUrl]: page(timelinePageFixture([TIMELINE_EVALUATION])),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(5);

    await userEvent.click(filter('Изменения позиции'));
    await findEvents(1);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(2);

    expect(requestUrls(requests)).toEqual([BASE, MORE_URL, WITHOUT_POSITION_CHANGES_URL, filteredMoreUrl]);
  });

  it('ignores a late response of the previous filter', async () => {
    const stale = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: () => stale.promise,
      [EVALUATIONS_ONLY_URL]: page(timelinePageFixture([TIMELINE_EVALUATION])),
      [WITHOUT_POSITION_CHANGES_URL]: page(timelinePageFixture([TIMELINE_EVALUATION, TIMELINE_RECOMMENDATION])),
    });
    await userEvent.click(toggle());

    await userEvent.click(filter('Изменения позиции'));
    await findEvents(2);
    stale.resolve(jsonResponse(firstTimelinePage()));
    await settle();

    expect(events()).toHaveLength(2);
    expect(screen.queryByText(/Размер позиции уменьшился/)).not.toBeInTheDocument();
    expect((requests[0]?.init?.signal as AbortSignal).aborted).toBe(true);
  });

  it('distinguishes an empty history from an empty filter result', async () => {
    renderTimeline({
      [BASE]: page(emptyTimelinePage()),
      [WITHOUT_POSITION_CHANGES_URL]: page(emptyTimelinePage()),
    });
    await userEvent.click(toggle());

    expect(await screen.findByText('В истории позиции пока нет событий.')).toBeVisible();
    await userEvent.click(filter('Изменения позиции'));

    expect(await screen.findByText('Событий выбранных типов нет.')).toBeVisible();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('PositionTimeline refresh', () => {
  it('replaces the loaded pages with a fresh first page and resets the cursor', async () => {
    const freshFirst = timelinePageFixture([CLOSED_POSITION_CHANGE, ...firstTimelinePage().items], 'fresh/2');
    const { requests } = renderTimeline({
      [BASE]: sequence(page(firstTimelinePage()), page(freshFirst)),
      [MORE_URL]: page(continuationTimelinePage()),
      [`${BASE}${cursorQuery('fresh/2')}`]: page(continuationTimelinePage()),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(5);

    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));

    const articles = await findEvents(4);
    expect(within(articles[0]!).getByRole('heading', { level: 3 })).toHaveTextContent('Позиция закрыта');
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await findEvents(6);
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL, BASE, `${BASE}${cursorQuery('fresh/2')}`]);
  });

  it('keeps the previously loaded history on a refresh error and does not continue the old cursor', async () => {
    renderTimeline({
      [BASE]: sequence(page(firstTimelinePage()), () => problem(503, 'service_unavailable')),
    });
    await userEvent.click(toggle());
    await findEvents(3);

    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Сервис временно недоступен. Повторите попытку позже.');
    expect(alert).toHaveTextContent('Показана ранее загруженная история.');
    expect(events()).toHaveLength(3);
    expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
    expect(within(alert).getByRole('button', { name: 'Повторить' })).toBeVisible();
  });

  it('applies only the latest of overlapping refreshes', async () => {
    const slow = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: sequence(
        page(firstTimelinePage(null)),
        () => slow.promise,
        page(timelinePageFixture([INCREASED_POSITION_CHANGE])),
      ),
    });
    await userEvent.click(toggle());
    await findEvents(3);

    const refreshStatus = screen.getByRole('status');
    expect(refreshStatus).toHaveTextContent('');
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    expect(screen.getByRole('status')).toBe(refreshStatus);
    expect(refreshStatus).toHaveTextContent('Обновляем историю…');
    expect(screen.getByText('Обновляем историю…', { selector: '.inline-status' })).toHaveAttribute('aria-hidden', 'true');
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    await findEvents(1);
    expect(refreshStatus).toHaveTextContent('');
    slow.resolve(jsonResponse(firstTimelinePage(null)));
    await settle();

    expect(events()).toHaveLength(1);
    expect(summaries()[0]).toMatch(/Размер позиции увеличился/);
    expect((requests[1]?.init?.signal as AbortSignal).aborted).toBe(true);
  });
});

describe('PositionTimeline session end', () => {
  const expectNoTimelineCommands = () => {
    expect(screen.queryByRole('button', { name: 'Обновить' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Повторить/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Показать ещё' })).not.toBeInTheDocument();
    for (const name of ['Изменения позиции', 'Оценки', 'Рекомендации', 'События сопровождения']) {
      expect(filter(name)).toBeDisabled();
    }
  };

  const tryTimelineCommands = async () => {
    await userEvent.click(filter('Изменения позиции'));
    await userEvent.click(filter('Оценки'));
    await userEvent.click(toggle());
    await userEvent.click(toggle());
    await settle();
  };

  it.each([
    ['an empty BFF 401', () => new Response(null, { status: 401 }), null],
    ['an API authentication_required problem', () => problem(401, 'authentication_required'), '00-trace-09'],
  ])('after %s on the first page offers only signing in again', async (_, response, traceId) => {
    const { onLogin, requests } = renderTimeline({ [BASE]: response });
    await userEvent.click(toggle());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Сессия завершена. Войдите снова.');
    if (traceId) expect(alert).toHaveTextContent(`Код диагностики: ${traceId}`);
    else expect(alert).not.toHaveTextContent('Код диагностики');
    expectNoTimelineCommands();

    await tryTimelineCommands();
    expect(requests).toHaveLength(1);
    expect(screen.getByRole('alert')).toHaveTextContent('Сессия завершена. Войдите снова.');
    expectNoTimelineCommands();

    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Войти снова' }));
    expect(onLogin).toHaveBeenCalledTimes(1);
    expect(requests).toHaveLength(1);
  });

  it('keeps loaded events and blocks refresh, filters and pagination after 401 on a continuation', async () => {
    const { onLogin, requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [MORE_URL]: () => new Response(null, { status: 401 }),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Сессия завершена. Войдите снова.');
    expect(alert).toHaveTextContent('Ранее загруженные события сохранены.');
    expect(events()).toHaveLength(3);
    expectNoTimelineCommands();

    await tryTimelineCommands();
    expect(requestUrls(requests)).toEqual([BASE, MORE_URL]);
    expect(events()).toHaveLength(3);
    expectNoTimelineCommands();

    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Войти снова' }));
    expect(onLogin).toHaveBeenCalledTimes(1);
  });

  it('keeps the previously loaded history after 401 on a refresh without further requests', async () => {
    const { requests } = renderTimeline({
      [BASE]: sequence(page(firstTimelinePage()), () => new Response(null, { status: 401 })),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Сессия завершена. Войдите снова.');
    expect(alert).toHaveTextContent('Показана ранее загруженная история.');
    expect(events()).toHaveLength(3);
    expectNoTimelineCommands();

    await tryTimelineCommands();
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
    expect(events()).toHaveLength(3);
  });
});

describe('PositionTimeline errors', () => {
  it.each([
    [403, 'access_forbidden', 'Недостаточно прав для просмотра истории позиции.'],
    [404, 'resource_not_found', 'История позиции недоступна.'],
  ])('shows a %s without a retry or server text and does not repeat it on reopen', async (status, code, text) => {
    const { requests } = renderTimeline({ [BASE]: () => problem(status, code) });
    await userEvent.click(toggle());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(text);
    expect(alert).not.toHaveTextContent('Server title must not be shown');
    expect(within(alert).queryByRole('button')).not.toBeInTheDocument();
    expect(screen.queryByText('В истории позиции пока нет событий.')).not.toBeInTheDocument();

    await userEvent.click(toggle());
    await userEvent.click(toggle());
    await settle();
    expect(requests).toHaveLength(1);
    expect(screen.getByRole('alert')).toHaveTextContent(text);
    expect(screen.getByRole('alert')).toBeVisible();
  });

  it.each([
    [403, 'access_forbidden', 'Недостаточно прав для просмотра истории позиции.'],
    [404, 'resource_not_found', 'История позиции недоступна.'],
  ])('keeps the explicit «Обновить» after a %s as a single user-initiated request', async (status, code, text) => {
    const { requests } = renderTimeline({ [BASE]: () => problem(status, code) });
    await userEvent.click(toggle());
    expect(await screen.findByRole('alert')).toHaveTextContent(text);
    await settle();
    expect(requests).toHaveLength(1);

    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));

    await waitFor(() => expect(requests).toHaveLength(2));
    expect(await screen.findByRole('alert')).toHaveTextContent(text);
    await settle();
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
    expect(within(screen.getByRole('alert')).queryByRole('button')).not.toBeInTheDocument();
  });

  it('clears a temporary error after a successful explicit refresh', async () => {
    const { requests } = renderTimeline({
      [BASE]: sequence(() => problem(503, 'service_unavailable'), page(firstTimelinePage())),
    });
    await userEvent.click(toggle());
    const alert = await screen.findByRole('alert');
    expect(within(alert).getByRole('button', { name: 'Повторить' })).toBeVisible();

    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));

    await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it.each([
    [400, 'validation_failed', 'Запрос истории отклонён: некорректные параметры запроса.'],
    [500, 'internal_error', 'Не удалось загрузить историю позиции. Повторите попытку позже.'],
    [503, 'service_unavailable', 'Сервис временно недоступен. Повторите попытку позже.'],
  ])('shows a %s with a diagnostic code and a retry of the first page', async (status, code, text) => {
    const { requests } = renderTimeline({
      [BASE]: sequence(() => problem(status, code), page(firstTimelinePage())),
    });
    await userEvent.click(toggle());

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent(text);
    expect(alert).toHaveTextContent('Код диагностики: 00-trace-09');
    expect(screen.queryByText('В истории позиции пока нет событий.')).not.toBeInTheDocument();

    await userEvent.click(within(alert).getByRole('button', { name: 'Повторить' }));
    await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
  });

  it.each(['initial', 'refresh'] as const)('сохраняет предсказуемый фокус при повторе %s', async (phase) => {
    const user = userEvent.setup();
    const response = deferred<Response>();
    const failure = () => problem(503, 'service_unavailable');
    const handlers: RouteHandler[] = [failure, () => response.promise];
    if (phase === 'refresh') handlers.unshift(page(firstTimelinePage()));
    renderTimeline({ [BASE]: sequence(...handlers) });

    await user.click(toggle());
    const refresh = screen.getByRole('button', { name: 'Обновить' });
    if (phase === 'refresh') {
      await findEvents(3);
      await user.click(refresh);
    }
    const retry = within(await screen.findByRole('alert')).getByRole('button', { name: 'Повторить' });
    retry.focus();
    await user.keyboard('{Enter}');
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(refresh).toHaveFocus();
    expect(screen.getByRole('status')).toHaveTextContent(
      phase === 'initial' ? 'Загружаем историю…' : 'Обновляем историю…',
    );

    if (phase === 'initial') {
      await act(async () => response.resolve(jsonResponse(firstTimelinePage())));
      await findEvents(3);
      expect(refresh).toHaveFocus();
    } else {
      await user.tab();
      const next = document.activeElement;
      expect(next).toHaveAttribute('type', 'checkbox');
      await act(async () => response.resolve(failure()));
      expect(await screen.findByRole('alert')).toHaveTextContent('Сервис временно недоступен');
      expect(next).toHaveFocus();
    }
  });

  it('loads the first page again on reopen after a retryable error', async () => {
    const { requests } = renderTimeline({
      [BASE]: sequence(() => problem(503, 'service_unavailable'), page(firstTimelinePage())),
    });
    await userEvent.click(toggle());
    expect(await screen.findByRole('alert')).toHaveTextContent('Сервис временно недоступен. Повторите попытку позже.');

    await userEvent.click(toggle());
    await userEvent.click(toggle());

    await findEvents(3);
    expect(requestUrls(requests)).toEqual([BASE, BASE]);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('reports a contract violation and a network failure explicitly', async () => {
    renderTimeline({
      [BASE]: sequence(
        () => jsonResponse({ items: [], nextCursor: null, hasMore: true }),
        () => {
          throw new TypeError('network down');
        },
      ),
    });
    await userEvent.click(toggle());

    expect(await screen.findByRole('alert')).toHaveTextContent('Получены некорректные данные истории позиции.');
    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Повторить' }));

    await waitFor(() =>
      expect(screen.getByRole('alert')).toHaveTextContent('Сервис временно недоступен. Повторите попытку позже.'),
    );
  });
});


describe('PositionTimeline realtime recovery', () => {
  it('сохраняет снимок на паузе после замены чтения при раскрытии', async () => {
    const updates = createAutoUpdates();
    const reopening = deferred<Response>();
    const manual = deferred<Response>();
    const recovery = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: sequence(
        page(firstTimelinePage(null)),
        () => reopening.promise,
        () => manual.promise,
        () => recovery.promise,
        page(timelinePageFixture([TIMELINE_EVALUATION])),
      ),
    }, updates);

    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(toggle());
    act(() => emitRealtime({ type: 'position.updated', positionId: POSITION_ID }));
    await userEvent.click(toggle());
    await waitFor(() => expect(requests).toHaveLength(2));
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    expect(requests[1]?.init?.signal?.aborted).toBe(true);
    expect(requests).toHaveLength(3);

    act(() => emitRealtime({ type: 'recovery' }));
    await waitFor(() => expect(requests).toHaveLength(4));
    expect(requests[2]?.init?.signal?.aborted).toBe(true);
    act(() => updates.toggle());
    await act(async () => {
      reopening.resolve(jsonResponse(emptyTimelinePage()));
      manual.resolve(jsonResponse(emptyTimelinePage()));
      recovery.resolve(jsonResponse(emptyTimelinePage()));
    });
    expect(updates.getSnapshot().mode).toBe('paused');
    expect(events()).toHaveLength(3);
    expect(requests[3]?.init?.signal?.aborted).toBe(true);
    expect(screen.getByRole('status')).toBeEmptyDOMElement();

    act(() => updates.toggle());
    await findEvents(1);
    expect(updates.getSnapshot().mode).toBe('live');
  });

  it('завершает ручное обновление до одного объединённого фонового чтения', async () => {
    const manual = deferred<Response>();
    const background = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: sequence(page(firstTimelinePage(null)), () => manual.promise, () => background.promise),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    await waitFor(() => expect(requests).toHaveLength(2));
    act(() => {
      emitRealtime({ type: 'position.updated', positionId: POSITION_ID });
      emitRealtime({ type: 'evaluation.updated', positionId: POSITION_ID });
    });
    await settle();
    expect(requests).toHaveLength(2);
    expect(requests[1]?.init?.signal?.aborted).toBe(false);

    await act(async () => manual.resolve(jsonResponse(timelinePageFixture([TIMELINE_EVALUATION]))));
    await findEvents(1);
    expect(requests).toHaveLength(3);
    expect(screen.queryByText('Обновляем историю…')).not.toBeInTheDocument();
    await act(async () => background.resolve(jsonResponse(emptyTimelinePage())));
    expect(await screen.findByText('В истории позиции пока нет событий.')).toBeVisible();
    expect(requests).toHaveLength(3);
  });

  it('не отдаёт приоритет уже поставленному в очередь фоновому чтению', async () => {
    const background = deferred<Response>();
    const manual = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: sequence(page(firstTimelinePage(null)), () => background.promise, () => manual.promise),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    act(() => {
      emitRealtime({ type: 'position.updated', positionId: POSITION_ID });
      emitRealtime({ type: 'evaluation.updated', positionId: POSITION_ID });
    });
    await waitFor(() => expect(requests).toHaveLength(2));
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    expect(requests[1]?.init?.signal?.aborted).toBe(true);
    await act(async () => background.resolve(jsonResponse(emptyTimelinePage())));
    await settle();
    expect(requests).toHaveLength(3);
    expect(requests[2]?.init?.signal?.aborted).toBe(false);

    await act(async () => manual.resolve(jsonResponse(timelinePageFixture([TIMELINE_EVALUATION]))));
    await findEvents(1);
    expect(requests).toHaveLength(3);
  });

  it.each(['ответ', 'пауза'] as const)('передаёт индикатор истории при recovery: %s', async (outcome) => {
    const updates = createAutoUpdates();
    const manual = deferred<Response>();
    const firstRecovery = deferred<Response>();
    const secondRecovery = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: sequence(page(firstTimelinePage(null)), () => manual.promise, () => firstRecovery.promise, () => secondRecovery.promise),
    }, updates);
    const status = () => screen.getByText('Обновляем историю…', { selector: '.inline-status' });
    const spinner = () => status().querySelector('.spinner');

    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(screen.getByRole('button', { name: 'Обновить' }));
    const manualSpinner = spinner();
    expect(manualSpinner).toHaveClass('spinner--continuous');
    act(() => emitRealtime({ type: 'recovery' }));
    await waitFor(() => expect(requests).toHaveLength(3));
    expect(requests[1]?.init?.signal?.aborted).toBe(true);
    expect(status()).toBeVisible();
    expect(spinner()).not.toHaveClass('spinner--continuous');
    const finiteSpinner = spinner();
    expect(finiteSpinner).not.toBe(manualSpinner);

    act(() => emitRealtime({ type: 'recovery' }));
    await waitFor(() => expect(requests).toHaveLength(4));
    expect(requests[2]?.init?.signal?.aborted).toBe(true);
    expect(spinner()).toBe(finiteSpinner);
    await act(async () => manual.resolve(jsonResponse(emptyTimelinePage())));
    await act(async () => firstRecovery.resolve(jsonResponse(emptyTimelinePage())));
    expect(events()).toHaveLength(3);
    expect(status()).toBeVisible();

    if (outcome === 'пауза') {
      act(() => updates.toggle());
      expect(requests[3]?.init?.signal?.aborted).toBe(true);
      expect(statusOrNull()).not.toBeInTheDocument();
      expect(screen.getByRole('status')).toBeEmptyDOMElement();
      await act(async () => secondRecovery.resolve(jsonResponse(emptyTimelinePage())));
      expect(events()).toHaveLength(3);
    } else {
      await act(async () => secondRecovery.resolve(jsonResponse(emptyTimelinePage())));
      expect(await screen.findByText('В истории позиции пока нет событий.')).toBeVisible();
    }
    expect(statusOrNull()).not.toBeInTheDocument();

    function statusOrNull() {
      return screen.queryByText('Обновляем историю…', { selector: '.inline-status' });
    }
  });

  it('keeps the block closed and replaces a pending open read without waiting', async () => {
    const slow = deferred<Response>();
    const { requests } = renderTimeline({ [BASE]: sequence(() => slow.promise, page(firstTimelinePage(null))) });
    act(() => emitRealtime({ type: 'recovery' }));
    expect(requests).toHaveLength(0);
    await userEvent.click(toggle());
    await waitFor(() => expect(requests).toHaveLength(1));
    act(() => emitRealtime({ type: 'recovery' }));
    await findEvents(3);
    expect(requests).toHaveLength(2);
    expect((requests[0]?.init?.signal as AbortSignal).aborted).toBe(true);
    await act(async () => slow.resolve(jsonResponse(emptyTimelinePage())));
    expect(events()).toHaveLength(3);
  });
});


describe('PositionTimeline закрытие во время realtime refresh', () => {
  it('повторяет отложенное чтение и позволяет загрузить свежий cursor', async () => {
    const slow = deferred<Response>();
    const fresh = deferred<Response>();
    const { requests } = renderTimeline({
      [BASE]: page(firstTimelinePage()),
      [WITHOUT_POSITION_CHANGES_URL]: sequence(page(timelinePageFixture([TIMELINE_EVALUATION], 'old')), () => slow.promise, () => fresh.promise),
      [`${WITHOUT_POSITION_CHANGES_URL}${cursorQuery('fresh')}`]: page(timelinePageFixture([TIMELINE_RECOMMENDATION])),
    });
    await userEvent.click(toggle());
    await findEvents(3);
    await userEvent.click(filter('Изменения позиции'));
    await findEvents(1);
    const manualStatus = screen.getByRole('status');
    act(() => emitRealtime({ type: 'position.updated', positionId: POSITION_ID }));
    await waitFor(() => expect(requests).toHaveLength(3));
    expect(manualStatus).toHaveTextContent('');
    act(() => emitRealtime({ type: 'evaluation.updated', positionId: POSITION_ID }));
    await userEvent.click(toggle());
    await act(async () => slow.resolve(jsonResponse(emptyTimelinePage())));
    await settle();
    expect(requests).toHaveLength(3);
    await userEvent.click(toggle());
    expect(filter('Изменения позиции')).not.toBeChecked();
    await waitFor(() => expect(requests).toHaveLength(4));
    await act(async () => fresh.resolve(jsonResponse(timelinePageFixture([TIMELINE_RECOMMENDATION], 'fresh'))));
    await findEvents(1);
    expect(screen.queryByText('Обновляем историю…')).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Показать ещё' }));
    await waitFor(() => expect(requestUrls(requests)).toContain(`${WITHOUT_POSITION_CHANGES_URL}${cursorQuery('fresh')}`));
    expect(requestUrls(requests)).not.toContain(`${WITHOUT_POSITION_CHANGES_URL}${cursorQuery('old')}`);
    expect(requests.some((request) => request.init?.method === 'POST')).toBe(false);
  });
});
