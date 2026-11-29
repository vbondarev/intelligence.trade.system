import { appendFileSync } from 'node:fs';
import type { Frame, Page, Request, Response } from '@playwright/test';

const trackedPaths = new Set([
  '/', '/app', '/account/login', '/account/web-login', '/account/web-login/continue',
  '/bff/auth/login', '/bff/auth/login/continue', '/bff/auth/login/error', '/bff/auth/session',
  '/connect/authorize', '/signin-oidc',
]);

function normalize(value: string, base?: string) {
  try {
    const url = new URL(value, base);
    const service = url.port === '18091' ? 'identity' : url.port === '18092' ? 'frontend' : undefined;
    if (!service || url.protocol !== 'http:' || url.hostname !== 'localhost') {
      return { service: 'other', path: '<other>' };
    }
    return { service, path: trackedPaths.has(url.pathname) ? url.pathname : '<other>' };
  } catch {
    return { service: 'other', path: '<other>' };
  }
}

export async function observeWebkitLogin(page: Page, filename: string, login: () => Promise<void>) {
  const started = Date.now();
  function record(event: string, fields: Record<string, unknown> = {}) {
    appendFileSync(filename, JSON.stringify({
      time: new Date().toISOString(), elapsed_ms: Date.now() - started, event, ...fields,
    }) + '\n');
  }

  const include = (request: Request) => request.isNavigationRequest()
    || normalize(request.url()).path === '/bff/auth/session';

  const onRequest = (request: Request) => {
    if (include(request)) {
      record('request', { method: request.method(), ...normalize(request.url()) });
    }
  };
  const onResponse = (response: Response) => {
    const request = response.request();
    if (include(request)) {
      const location = response.headers().location;
      record('response', {
        method: request.method(), ...normalize(response.url()), status: response.status(),
        ...(location ? { location: normalize(location, response.url()) } : {}),
      });
    }
  };
  const onFailure = (request: Request) => {
    if (include(request)) record('request-failed', { method: request.method(), ...normalize(request.url()) });
  };
  const onFrame = (frame: Frame) => {
    if (frame === page.mainFrame()) record('main-frame', normalize(frame.url()));
  };
  const onDom = () => record('domcontentloaded', normalize(page.url()));
  const onLoad = () => record('load', normalize(page.url()));

  page.on('request', onRequest);
  page.on('response', onResponse);
  page.on('requestfailed', onFailure);
  page.on('framenavigated', onFrame);
  page.on('domcontentloaded', onDom);
  page.on('load', onLoad);
  record('login-start');
  try {
    await login();
    record('login-complete', normalize(page.url()));
  } finally {
    record('login-end', normalize(page.url()));
    page.off('request', onRequest);
    page.off('response', onResponse);
    page.off('requestfailed', onFailure);
    page.off('framenavigated', onFrame);
    page.off('domcontentloaded', onDom);
    page.off('load', onLoad);
  }
}
