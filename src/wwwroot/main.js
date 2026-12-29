import { boot, ready, fail, surface } from './lab.js';

const DEFAULTS = { yaw: 14, pitch: 10, distance: 8, bounces: 4, softness: 50, quality: 'balanced' };
const QUALITY = {
  fast: { width: 480, height: 300, samples: 24 },
  balanced: { width: 640, height: 400, samples: 64 },
  high: { width: 960, height: 600, samples: 128 },
  ultra: { width: 1280, height: 800, samples: 256 },
};
const STATE_LABELS = { preview: '미리보기', refining: '다듬는 중', done: '완성', benchmark: '속도 측정 중', error: '중단됨' };

/** Time slice per call; the page handles input and paints between slices. */
const SLICE_MS = 24;

const $ = (id) => document.getElementById(id);
const canvas = $('view');
const inputs = Object.fromEntries(['yaw', 'pitch', 'distance', 'bounces', 'softness', 'quality'].map((id) => [id, $(id)]));
const mode = location.pathname.includes('/aot/') ? 'aot' : 'interpreter';
if (mode === 'aot') {
  $('mode-interpreter').href = '../';
  $('mode-aot').href = './';
}
$(`mode-${mode}`).setAttribute('aria-current', 'page');
const clamp = (value, min, max) => Math.min(max, Math.max(min, value));

// Kept apart from the sliders, which round to whole steps and would swallow slow drags.
const camera = { yaw: DEFAULTS.yaw, pitch: DEFAULTS.pitch, distance: DEFAULTS.distance };

let api;
let draw;
let address;
let samples = 0;
let viewDirty = true;
let previewScale = 4;
let benchmarkPrefix;
let benchmarking = false;
let halted = false;
let holdUntil = 0;
let holdTimer = 0;

// MessageChannel yields to the event loop without setTimeout's minimum delay.
const channel = new MessageChannel();
let scheduled = false;
channel.port1.onmessage = () => {
  scheduled = false;
  try {
    step();
  } catch (error) {
    halted = true;
    console.error(error);
    showState('error');
    $('benchmark').disabled = true;
    $('benchmark').textContent = '측정 불가';
    $('save-message').textContent = '계산 중 오류가 발생했습니다. 페이지를 새로 고쳐 주세요.';
  }
};

function schedule() {
  if (scheduled || halted || document.hidden) return;
  scheduled = true;
  channel.port2.postMessage(null);
}

function step() {
  const { samples: target } = QUALITY[inputs.quality.value];

  if (viewDirty) {
    viewDirty = false;
    api.SetView(+inputs.yaw.value, +inputs.pitch.value, +inputs.distance.value,
      +inputs.bounces.value, inputs.softness.value / 100);
    const start = performance.now();
    api.Preview(previewScale);
    const elapsed = performance.now() - start;
    draw(address);
    // Coarser or finer blocks keep the preview responsive on any machine.
    if (elapsed > 60 && previewScale < 12) previewScale++;
    else if (elapsed < 22 && previewScale > 2) previewScale--;
    samples = 0;
    showProgress(target);
    showState('preview');
    schedule();
    return;
  }

  if (benchmarking) {
    stepBenchmark();
    return;
  }

  // Wait for the camera to settle before sharpening.
  const wait = holdUntil - performance.now();
  if (wait > 0) {
    clearTimeout(holdTimer);
    holdTimer = setTimeout(schedule, wait);
    return;
  }

  if (samples < target) {
    samples = api.Refine(SLICE_MS, target);
    draw(address);
    showProgress(target);
  }
  showState(samples < target ? 'refining' : 'done');
  if (samples < target) schedule();
}

function showState(state) {
  const element = $('render-state');
  if (element.dataset.state === state) return;
  element.dataset.state = state;
  element.textContent = STATE_LABELS[state];
}

function showProgress(target) {
  const speed = api.RaysPerSecond();
  const seconds = api.RenderSeconds();
  $('samples').textContent = `${samples} / ${target}`;
  $('speed').textContent = speed ? formatRays(speed) : '–';
  $('elapsed').textContent = `${seconds.toFixed(1)}초`;
  $('progress').value = samples >= target ? 1 : (samples + api.PassProgress()) / target;
}

function formatRays(perSecond) {
  return perSecond >= 1e6 ? `${(perSecond / 1e6).toFixed(2)}M` : `${Math.round(perSecond / 1e3)}K`;
}

function showControlValues() {
  $('yaw-value').textContent = `${inputs.yaw.value}°`;
  $('pitch-value').textContent = `${inputs.pitch.value}°`;
  $('distance-value').textContent = Number(inputs.distance.value).toFixed(1);
  $('bounces-value').textContent = `${inputs.bounces.value}회`;
  $('softness-value').textContent = `${inputs.softness.value}%`;
}

/** Restarts the image. `settle` delays refinement while the user is still moving. */
function invalidate(settle = true) {
  viewDirty = true;
  holdUntil = settle ? performance.now() + 220 : 0;
  showControlValues();
  schedule();
}

function orbit(yawDelta, pitchDelta) {
  camera.yaw = ((((camera.yaw + yawDelta + 180) % 360) + 360) % 360) - 180;
  camera.pitch = clamp(camera.pitch + pitchDelta, +inputs.pitch.min, +inputs.pitch.max);
  inputs.yaw.value = Math.round(camera.yaw);
  inputs.pitch.value = Math.round(camera.pitch);
  invalidate();
}

function zoom(factor) {
  camera.distance = clamp(camera.distance * factor, +inputs.distance.min, +inputs.distance.max);
  inputs.distance.value = camera.distance.toFixed(1);
  invalidate();
}

function resize() {
  const { width, height } = QUALITY[inputs.quality.value];
  canvas.width = width;
  canvas.height = height;
  address = api.Resize(width, height);
}

function resetCamera() {
  for (const name of Object.keys(camera)) {
    camera[name] = DEFAULTS[name];
    inputs[name].value = camera[name];
  }
  invalidate(false);
}

function reset() {
  const resized = inputs.quality.value !== DEFAULTS.quality;
  for (const name of ['quality', 'bounces', 'softness']) inputs[name].value = DEFAULTS[name];
  if (resized) resize();
  resetCamera();
}

function savePng() {
  const name = `raytrace-${canvas.width}x${canvas.height}-${samples}spp.png`;
  canvas.toBlob((blob) => {
    if (!blob) {
      $('save-message').textContent = 'PNG를 만들지 못했습니다.';
      return;
    }
    const link = document.createElement('a');
    link.href = URL.createObjectURL(blob);
    link.download = name;
    link.click();
    setTimeout(() => URL.revokeObjectURL(link.href), 1000);
    $('save-message').textContent = `${name} 파일을 저장했습니다.`;
  }, 'image/png');
}

function startBenchmark() {
  benchmarking = true;
  $('benchmark').disabled = true;
  $('benchmark').textContent = '측정 중…';
  $('bench-verdict').textContent = '';
  api.StartBenchmark();
  showState('benchmark');
  schedule();
}

function stepBenchmark() {
  showState('benchmark');
  if (!api.StepBenchmark(SLICE_MS)) {
    schedule();
    return;
  }
  benchmarking = false;
  $('benchmark').disabled = false;
  $('benchmark').textContent = '다시 측정';
  const results = loadResults();
  results[mode] = { ms: api.BenchmarkMilliseconds(), rays: api.BenchmarkRays() };
  try {
    localStorage.setItem(benchmarkPrefix + mode, JSON.stringify(results[mode]));
  } catch {
    // Storage can be blocked; the current result is still shown.
  }
  showResults(results);
  schedule();
}

/** Results of both builds, shared through this origin's local storage. */
function loadResults() {
  const results = {};
  for (const name of ['interpreter', 'aot']) {
    try {
      const { ms, rays } = JSON.parse(localStorage.getItem(benchmarkPrefix + name)) ?? {};
      if (Number.isFinite(ms) && ms > 0 && Number.isSafeInteger(rays) && rays > 0) results[name] = { ms, rays };
    } catch {
      // A blocked or damaged entry must not hide the other build's result.
    }
  }
  return results;
}

function showResults(results) {
  for (const name of ['interpreter', 'aot']) {
    const result = results[name];
    $(`bench-${name}-time`).textContent = result ? `${Math.round(result.ms).toLocaleString('ko-KR')}ms` : '–';
    $(`bench-${name}-rays`).textContent = result ? result.rays.toLocaleString('ko-KR') : '–';
    $(`bench-${name}-speed`).textContent = result ? formatRays((result.rays * 1000) / result.ms) : '–';
  }
  const { interpreter, aot } = results;
  if (interpreter && aot) {
    const ratio = interpreter.ms / aot.ms;
    $('bench-verdict').textContent = ratio >= 1
      ? `AOT가 인터프리터보다 ${ratio.toFixed(1)}배 빠릅니다.`
      : `인터프리터가 AOT보다 ${(1 / ratio).toFixed(1)}배 빠릅니다.`;
  } else if (interpreter || aot) {
    const other = interpreter ? 'AOT 컴파일' : '인터프리터';
    $('bench-verdict').textContent = `측정 완료. ${other} 버전에서도 측정하면 속도를 비교합니다.`;
  } else {
    $('bench-verdict').textContent = '';
  }
}

function bindControls() {
  for (const name of ['yaw', 'pitch', 'distance']) {
    inputs[name].addEventListener('input', () => {
      camera[name] = +inputs[name].value;
      invalidate();
    });
  }
  inputs.bounces.addEventListener('input', () => invalidate());
  inputs.softness.addEventListener('input', () => invalidate());
  inputs.quality.addEventListener('change', () => {
    resize();
    invalidate(false);
  });
  $('reset').addEventListener('click', reset);
  $('save').addEventListener('click', savePng);
  $('benchmark').addEventListener('click', startBenchmark);
  document.addEventListener('visibilitychange', schedule);
  window.addEventListener('storage', event => {
    if (event.key === null || event.key.startsWith(benchmarkPrefix)) showResults(loadResults());
  });

  const pointers = new Map();
  canvas.addEventListener('pointerdown', (event) => {
    if (event.button !== 0) return;
    canvas.setPointerCapture(event.pointerId);
    pointers.set(event.pointerId, { x: event.clientX, y: event.clientY });
  });
  canvas.addEventListener('pointermove', (event) => {
    const last = pointers.get(event.pointerId);
    if (!last) return;
    const next = { x: event.clientX, y: event.clientY };
    pointers.set(event.pointerId, next);
    if (pointers.size === 1) {
      orbit((last.x - next.x) * 0.35, (next.y - last.y) * 0.25);
    } else if (pointers.size === 2) {
      const [, other] = [...pointers].find(([id]) => id !== event.pointerId);
      const after = Math.hypot(next.x - other.x, next.y - other.y);
      if (after > 0) zoom(Math.hypot(last.x - other.x, last.y - other.y) / after);
    }
  });
  const release = (event) => pointers.delete(event.pointerId);
  canvas.addEventListener('pointerup', release);
  canvas.addEventListener('pointercancel', release);
  canvas.addEventListener('lostpointercapture', release);

  canvas.addEventListener('wheel', (event) => {
    event.preventDefault();
    const lines = event.deltaMode === WheelEvent.DOM_DELTA_LINE ? 16 : 1;
    zoom(Math.exp(event.deltaY * lines * 0.0012));
  }, { passive: false });

  const keys = {
    ArrowLeft: () => orbit(-5, 0),
    ArrowRight: () => orbit(5, 0),
    ArrowUp: () => orbit(0, 3),
    ArrowDown: () => orbit(0, -3),
    '+': () => zoom(0.9),
    '=': () => zoom(0.9),
    '-': () => zoom(1.1),
    r: resetCamera,
    R: resetCamera,
  };
  canvas.addEventListener('keydown', (event) => {
    const action = keys[event.key];
    if (!action || event.ctrlKey || event.metaKey || event.altKey) return;
    event.preventDefault();
    action();
  });

  for (const id of ['camera-controls', 'render-controls', 'reset', 'save', 'benchmark']) $(id).disabled = false;
}

showControlValues();

try {
  const dotnet = await boot(import.meta.resolve('./_framework/dotnet.js'));
  api = dotnet.exports.RayLab;
  // A runtime upgrade can change both the timing and the ray count of the fixed scene.
  const { productVersion } = dotnet.runtime.runtimeBuildInfo;
  benchmarkPrefix = `wasm-lab:ray:benchmark:v2:${productVersion}:`;
  showResults(loadResults());
  // Browsers may restore form values on reload; start from the documented defaults.
  for (const [name, value] of Object.entries(DEFAULTS)) inputs[name].value = value;
  showControlValues();
  resize();
  draw = surface(canvas, dotnet.runtime);
  step(); // paint the first preview before announcing readiness
  bindControls();
  ready(`.NET ${productVersion} 실행 준비 완료`);
} catch (error) {
  fail(error);
}
