'use strict';

const test = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

const physicsPath = path.resolve(__dirname, '../dist/physics.js');

function loadClassicScript() {
  const code = fs.readFileSync(physicsPath, 'utf8');
  const context = { globalThis: null };
  context.globalThis = context;
  vm.runInNewContext(code, context, { filename: 'physics.js' });
  return context.RangePhysics;
}

const RangePhysics = loadClassicScript();

const PRESET_ORIGIN = { x: 0.5, y: 1.6, z: 0 };
const PRESET_TARGET = { x: 0, y: 1.8, z: 16, radius: 1.25 };

function simulateUntilSettled(initialState, fps, maxSeconds = 10) {
  const dt = 1 / fps;
  let state = initialState;
  const maxFrames = Math.ceil(maxSeconds * fps);
  for (let i = 0; i < maxFrames && state.status === 'flying'; i += 1) {
    state = RangePhysics.advance(state, dt);
  }
  return state;
}

test('classic script exposes globalThis.RangePhysics.launch and advance', () => {
  assert.ok(RangePhysics, 'RangePhysics should be defined on globalThis');
  assert.equal(typeof RangePhysics.launch, 'function');
  assert.equal(typeof RangePhysics.advance, 'function');

  const state = RangePhysics.launch({
    origin: PRESET_ORIGIN,
    direction: { x: 0, y: 0.05, z: 1 },
    draw: 0.8,
    wind: { x: 0, y: 0, z: 0 },
    target: PRESET_TARGET
  });

  assert.equal(state.status, 'flying');
  assert.equal(state.score, 0);
  assert.equal(state.position.x, PRESET_ORIGIN.x);
  assert.equal(state.position.y, PRESET_ORIGIN.y);
  assert.equal(state.position.z, PRESET_ORIGIN.z);
  assert.ok(state.velocity.z > 0);
});

test('free flight without wind curves downward under gravity and stays centered in x', () => {
  const initial = RangePhysics.launch({
    origin: { x: 0, y: 2.0, z: 0 },
    direction: { x: 0, y: 0.1, z: 1 },
    draw: 0.6,
    wind: { x: 0, y: 0, z: 0 },
    target: { x: 0, y: 1.8, z: 100, radius: 1.0 }
  });

  const mid = RangePhysics.advance(initial, 0.35);
  assert.equal(mid.status, 'flying');
  assert.equal(mid.score, 0);
  assert.ok(Math.abs(mid.position.x) < 1e-12, 'no lateral drift without wind');
  assert.ok(mid.velocity.y < initial.velocity.y, 'vertical velocity decreases under gravity');

  const settled = simulateUntilSettled(initial, 60, 5);
  assert.equal(settled.status, 'ground');
  assert.equal(settled.score, 0);
  assert.equal(settled.position.y, 0);
  assert.ok(settled.position.z > 0);
});

test('opposite crosswinds deflect arrow symmetrically in opposite x directions', () => {
  const symmetricParams = {
    origin: { x: 0, y: 1.6, z: 0 },
    direction: { x: 0, y: 1.1, z: 16 },
    draw: 0.85,
    target: { x: 0, y: 1.8, z: 100, radius: 1.25 }
  };

  const posWind = simulateUntilSettled(
    RangePhysics.launch({ ...symmetricParams, wind: { x: 6, y: 0, z: 0 } }),
    60,
    6
  );
  const negWind = simulateUntilSettled(
    RangePhysics.launch({ ...symmetricParams, wind: { x: -6, y: 0, z: 0 } }),
    60,
    6
  );
  const calm = simulateUntilSettled(
    RangePhysics.launch({ ...symmetricParams, wind: { x: 0, y: 0, z: 0 } }),
    60,
    6
  );

  assert.equal(posWind.status, 'ground');
  assert.equal(negWind.status, 'ground');
  assert.ok(posWind.position.x > calm.position.x + 0.1, 'positive +x wind pushes arrow right (+x)');
  assert.ok(negWind.position.x < calm.position.x - 0.1, 'negative -x wind pushes arrow left (-x)');
  assert.ok(
    Math.abs((posWind.position.x - calm.position.x) + (negWind.position.x - calm.position.x)) < 1e-12,
    'opposite crosswind deflections relative to calm shot are symmetric'
  );
});

test('target edge hit scores 1 and just-outside miss keeps flying until ground', () => {
  const nearTargetOrigin = { x: 0, y: 1.8, z: 14 };
  const target = { x: 0, y: 1.8, z: 16, radius: 1.25 };

  // Compensate slightly for small gravity drop over 2 units (~0.06s)
  const edgeHit = simulateUntilSettled(
    RangePhysics.launch({
      origin: { x: target.radius - 0.02, y: 1.812, z: 14 },
      direction: { x: 0, y: 0, z: 1 },
      draw: 1.0,
      wind: { x: 0, y: 0, z: 0 },
      target
    }),
    60,
    3
  );

  assert.equal(edgeHit.status, 'target');
  assert.equal(edgeHit.score, 1);
  assert.equal(edgeHit.position.z, target.z);

  const edgeMiss = simulateUntilSettled(
    RangePhysics.launch({
      origin: { x: target.radius + 0.02, y: 1.812, z: 14 },
      direction: { x: 0, y: 0, z: 1 },
      draw: 1.0,
      wind: { x: 0, y: 0, z: 0 },
      target
    }),
    60,
    5
  );

  assert.equal(edgeMiss.status, 'ground');
  assert.equal(edgeMiss.score, 0);
  assert.ok(edgeMiss.position.z > target.z, 'missed arrow continues past target plane before hitting ground');
});

test('bullseye hit scores 10 and preset range flight time is around 0.5s to 1.0s', () => {
  const initial = RangePhysics.launch({
    origin: PRESET_ORIGIN,
    direction: { x: -0.5, y: 1.15, z: 16 },
    draw: 0.85,
    wind: { x: 0, y: 0, z: 0 },
    target: PRESET_TARGET
  });

  const settled = simulateUntilSettled(initial, 60, 5);
  assert.equal(settled.status, 'target');
  assert.ok(settled.score >= 8 && settled.score <= 10, `expected high score, got ${settled.score}`);
  assert.ok(
    settled.elapsedTime >= 0.45 && settled.elapsedTime <= 1.0,
    `expected flight time ~0.5-1.0s, got ${settled.elapsedTime}`
  );

  // Direct close bullseye check
  const bullseye = simulateUntilSettled(
    RangePhysics.launch({
      origin: { x: 0, y: 1.805, z: 15 },
      direction: { x: 0, y: 0, z: 1 },
      draw: 1.0,
      wind: { x: 0, y: 0, z: 0 },
      target: PRESET_TARGET
    }),
    60,
    2
  );
  assert.equal(bullseye.status, 'target');
  assert.equal(bullseye.score, 10);
});

test('high-speed arrow crossing target plane in a large elapsed step is caught by segment collision', () => {
  const initial = RangePhysics.launch({
    origin: { x: 0, y: 1.8, z: 0 },
    direction: { x: 0, y: 0.105, z: 1 },
    draw: 1.0,
    wind: { x: 0, y: 0, z: 0 },
    target: PRESET_TARGET
  });

  // Advance by a huge 2.0s frame at once
  const afterLargeStep = RangePhysics.advance(initial, 2.0);
  assert.equal(afterLargeStep.status, 'target');
  assert.equal(afterLargeStep.position.z, PRESET_TARGET.z);
  assert.ok(afterLargeStep.score >= 1 && afterLargeStep.score <= 10);

  // Subsequent advance keeps frozen hit state
  const afterExtra = RangePhysics.advance(afterLargeStep, 1.0);
  assert.deepEqual(afterExtra, afterLargeStep);
});

test('ground collision takes priority when arrow hits ground before reaching target plane', () => {
  const initial = RangePhysics.launch({
    origin: { x: 0, y: 0.5, z: 0 },
    direction: { x: 0, y: -0.2, z: 1 },
    draw: 0.8,
    wind: { x: 0, y: 0, z: 0 },
    target: { x: 0, y: 0.2, z: 5, radius: 1.0 }
  });

  const settled = simulateUntilSettled(initial, 60, 5);
  assert.equal(settled.status, 'ground');
  assert.equal(settled.score, 0);
  assert.equal(settled.position.y, 0);
  assert.ok(settled.position.z < 5);
});

test('30, 60, and 144 FPS produce identical final landing positions and scores', () => {
  const scenarios = [
    {
      name: 'target hit with crosswind',
      params: {
        origin: PRESET_ORIGIN,
        direction: { x: -0.7, y: 1.2, z: 16 },
        draw: 0.85,
        wind: { x: 3.5, y: 0, z: -1.5 },
        target: PRESET_TARGET
      }
    },
    {
      name: 'ground landing after missing target',
      params: {
        origin: PRESET_ORIGIN,
        direction: { x: 2.2, y: 1.5, z: 16 },
        draw: 0.7,
        wind: { x: -4.0, y: 0, z: 2.0 },
        target: PRESET_TARGET
      }
    }
  ];

  for (const scenario of scenarios) {
    const r30 = simulateUntilSettled(RangePhysics.launch(scenario.params), 30, 6);
    const r60 = simulateUntilSettled(RangePhysics.launch(scenario.params), 60, 6);
    const r144 = simulateUntilSettled(RangePhysics.launch(scenario.params), 144, 6);

    assert.equal(r30.status, r60.status, `${scenario.name}: 30 vs 60 status`);
    assert.equal(r60.status, r144.status, `${scenario.name}: 60 vs 144 status`);
    assert.equal(r30.score, r60.score, `${scenario.name}: 30 vs 60 score`);
    assert.equal(r60.score, r144.score, `${scenario.name}: 60 vs 144 score`);
    assert.deepEqual(r30.position, r60.position, `${scenario.name}: 30 vs 60 position`);
    assert.deepEqual(r60.position, r144.position, `${scenario.name}: 60 vs 144 position`);
    assert.deepEqual(r30.velocity, r60.velocity, `${scenario.name}: 30 vs 60 velocity`);
    assert.deepEqual(r60.velocity, r144.velocity, `${scenario.name}: 60 vs 144 velocity`);
  }
});
