import assert from 'node:assert/strict';
import { chromium } from 'playwright-core';
import { serve } from './serve.mjs';

// A plain subdirectory with no cross-origin isolation or SPA rewrites, as on Pages.
export async function verify(test) {
  const local = process.argv[2] ? null : await serve();
  const base = local?.url ?? process.argv[2];
  let browser;
  const errors = [];
  try {
    browser = await chromium.launch({ channel: 'chrome' });
    const context = await browser.newContext({ locale: 'ko-KR', viewport: { width: 1366, height: 820 } });
    context.setDefaultTimeout(20000);
    context.on('weberror', e => errors.push(String(e.error())));
    context.on('console', msg => { if (msg.type() === 'error') errors.push(msg.text()); });
    context.on('request', request => {
      const url = request.url();
      if (url.startsWith('http') && !url.startsWith(base)) errors.push(`하위 경로 이탈: ${url}`);
      if (/blazor\.webassembly/i.test(url)) errors.push(`Blazor 런타임: ${url}`);
    });
    context.on('response', response => {
      if (response.status() >= 400) errors.push(`${response.status()} ${response.url()}`);
    });
    async function checkPage(page) {
      if (await page.locator('body[data-lab]').count()) {
        await page.waitForSelector('body[data-state]', { timeout: 90000 });
        assert.equal(await page.getAttribute('body', 'data-state'), 'ready', await page.textContent('#status'));
        const { productVersion, wasmEnableThreads } = await page.evaluate(() => getDotnetRuntime(0).runtimeBuildInfo);
        assert.match(productVersion, /^11\.0\./, '브라우저가 .NET 11 런타임을 로드하지 않았습니다.');
        assert.equal(wasmEnableThreads, false, 'Pages에서는 단일 스레드 런타임이 필요합니다.');
        assert.equal(await page.evaluate(() => crossOriginIsolated), false);
        console.log(`✓ 브라우저 런타임: .NET ${productVersion} · 단일 스레드`);
      }
      for (const width of [390, 1366]) {
        await page.setViewportSize({ width, height: 820 });
        assert.ok(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth), `${page.url()} ${width}px 가로 넘침`);
      }
      assert.deepEqual(errors, []);
      console.log(`✓ ${page.url()} · ${await page.title()}`);
    }
    const page = await context.newPage();
    const response = await page.goto(base, { waitUntil: 'load', timeout: 90000 });
    assert.equal(response.status(), 200);
    await checkPage(page);
    await test(page, checkPage);
    assert.deepEqual(errors, []);
  } catch (error) {
    if (errors.length) console.error(errors);
    throw error;
  } finally {
    await browser?.close();
    local?.server.close();
  }
}
