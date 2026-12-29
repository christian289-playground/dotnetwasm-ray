import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { verify } from './browser.mjs';

async function render(page, mode) {
  await page.selectOption('#quality', 'fast');
  const canvas = page.locator('#view');
  const yaw = await page.inputValue('#yaw');
  await canvas.press('ArrowRight');
  assert.notEqual(await page.inputValue('#yaw'), yaw);
  // Change only the live AOT view. The benchmark must still trace the same fixed scene.
  if (mode === 'aot') await page.press('#bounces', 'ArrowRight');
  await page.waitForFunction(() => document.querySelector('#progress').value > 0);
  await page.click('#benchmark');
  await page.waitForFunction(id => document.querySelector('#render-state').dataset.state === 'error' ||
    (!document.querySelector('#benchmark').disabled && document.getElementById(id).textContent.endsWith('ms')),
    `bench-${mode}-time`, { timeout: 90000 });
  assert.notEqual(await page.getAttribute('#render-state', 'data-state'), 'error');
  const rays = await page.textContent(`#bench-${mode}-rays`);
  assert.ok(Number(rays.replaceAll(',', '')) >= 240 * 150 * 4);

  // The live image must resume after the benchmark, including the partial bottom row of tiles.
  await page.waitForSelector('#render-state:is([data-state=done], [data-state=error])', { timeout: 180000 });
  assert.equal(await page.getAttribute('#render-state', 'data-state'), 'done');
  assert.equal(await page.locator('#progress').evaluate(el => el.value), 1);
  assert.ok(await canvas.evaluate(c => {
    const data = c.getContext('2d').getImageData(0, 0, c.width, c.height).data;
    return new Set(new Uint32Array(data.buffer)).size > 64;
  }), '장면이 비어 있습니다.');

  const download = page.waitForEvent('download');
  await page.click('#save');
  const png = await download;
  assert.equal(png.suggestedFilename(), 'raytrace-480x300-24spp.png');
  const bytes = await readFile(await png.path());
  assert.equal(bytes.subarray(0, 8).toString('hex'), '89504e470d0a1a0a');
  assert.equal(bytes.readUInt32BE(16), 480);
  assert.equal(bytes.readUInt32BE(20), 300);
  console.log(`✓ ${mode}: 24표본 완성·PNG 저장·고정 장면 ${rays}개 광선`);
  return rays;
}

await verify(async (interpreter, checkPage) => {
  const home = interpreter.url();
  const rays = await render(interpreter, 'interpreter');
  const aot = await interpreter.context().newPage();
  const url = await interpreter.locator('#mode-aot').evaluate(link => link.href);
  assert.equal(url, new URL('aot/', home).href);
  await aot.goto(url, { timeout: 90000 });
  await checkPage(aot);
  assert.equal(await aot.locator('#mode-interpreter').evaluate(link => link.href), home);
  assert.equal(await aot.textContent('#bench-interpreter-rays'), rays);
  assert.equal(await render(aot, 'aot'), rays);
  const comparison = await aot.textContent('#bench-verdict');
  assert.match(comparison, /[0-9]+[.][0-9]배/);
  await interpreter.waitForFunction(text => document.querySelector('#bench-verdict').textContent === text, comparison);
  assert.equal(await interpreter.textContent('#bench-aot-rays'), rays);
  console.log('✓ 두 탭의 고정 장면 비교:', comparison);

  const settings = () => aot.locator('#render-controls input, #quality').evaluateAll(items => items.map(i => i.value));
  const camera = () => aot.locator('#camera-controls input').evaluateAll(items => items.map(i => i.value));
  await aot.press('#softness', 'ArrowLeft');
  await aot.press('#view', 'ArrowUp');
  await aot.press('#view', '-');
  const custom = await settings();
  await aot.press('#view', 'r');
  assert.deepEqual(await camera(), ['14', '10', '8']);
  assert.deepEqual(await settings(), custom);
  await aot.click('#reset');
  assert.deepEqual(await settings(), ['balanced', '4', '50']);
  console.log('✓ 시점만 복원하는 R과 전체 초기화 구분');
});
