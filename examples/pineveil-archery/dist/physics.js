(function (root) {
  'use strict';

  var FIXED_DT = 1 / 240;
  var GRAVITY = 6.8;
  var DRAG_COEFF = 0.012;
  var MIN_SPEED = 10;
  var MAX_SPEED = 36;
  var MAX_FLIGHT_STEPS = 240 * 60; // 60 seconds safety cap
  var EPSILON = 1e-12;

  function toFiniteNumber(value, fallback) {
    return typeof value === 'number' && Number.isFinite(value) ? value : fallback;
  }

  function cloneVec3(vec, fallback) {
    var base = fallback || { x: 0, y: 0, z: 0 };
    if (!vec || typeof vec !== 'object') {
      return { x: base.x, y: base.y, z: base.z };
    }
    return {
      x: toFiniteNumber(vec.x, base.x),
      y: toFiniteNumber(vec.y, base.y),
      z: toFiniteNumber(vec.z, base.z)
    };
  }

  function normalizeVec3(vec) {
    var v = cloneVec3(vec, { x: 0, y: 0, z: 1 });
    var len = Math.hypot(v.x, v.y, v.z);
    if (len <= EPSILON) {
      return { x: 0, y: 0, z: 1 };
    }
    return {
      x: v.x / len,
      y: v.y / len,
      z: v.z / len
    };
  }

  function clamp(value, min, max) {
    if (value < min) return min;
    if (value > max) return max;
    return value;
  }

  function normalizeTarget(target) {
    if (!target || typeof target !== 'object') {
      return null;
    }
    var radius = toFiniteNumber(target.radius, 0);
    if (radius <= 0) {
      return null;
    }
    return {
      x: toFiniteNumber(target.x, 0),
      y: toFiniteNumber(target.y, 0),
      z: toFiniteNumber(target.z, 0),
      radius: radius
    };
  }

  function cloneState(state) {
    return {
      position: cloneVec3(state.position),
      velocity: cloneVec3(state.velocity),
      status: state.status,
      score: state.score,
      elapsedTime: toFiniteNumber(state.elapsedTime, 0),
      accumulator: toFiniteNumber(state.accumulator, 0),
      draw: toFiniteNumber(state.draw, 0),
      wind: cloneVec3(state.wind),
      target: normalizeTarget(state.target),
      hitDistance: state.hitDistance === null || state.hitDistance === undefined
        ? null
        : toFiniteNumber(state.hitDistance, null)
    };
  }

  function computeAcceleration(velocity, wind) {
    var relX = velocity.x - wind.x;
    var relY = velocity.y - wind.y;
    var relZ = velocity.z - wind.z;
    var relSpeed = Math.hypot(relX, relY, relZ);
    var dragFactor = -DRAG_COEFF * relSpeed;

    return {
      x: dragFactor * relX,
      y: -GRAVITY + dragFactor * relY,
      z: dragFactor * relZ
    };
  }

  function lerpVec3(a, b, t) {
    return {
      x: a.x + (b.x - a.x) * t,
      y: a.y + (b.y - a.y) * t,
      z: a.z + (b.z - a.z) * t
    };
  }

  function computeRingScore(radialDistance, targetRadius) {
    if (radialDistance > targetRadius + EPSILON) {
      return 0;
    }
    if (radialDistance <= EPSILON) {
      return 10;
    }
    var normalized = clamp(radialDistance / targetRadius, 0, 1);
    var score = 11 - Math.ceil(normalized * 10);
    return clamp(score, 1, 10);
  }

  function checkSegmentGround(p0, p1) {
    if (p0.y > 0 && p1.y <= 0) {
      var denom = p1.y - p0.y;
      var t = denom !== 0 ? clamp(-p0.y / denom, 0, 1) : 1;
      return { t: t };
    }
    if (p0.y <= 0 && p1.y <= 0) {
      return { t: 0 };
    }
    return null;
  }

  function checkSegmentTarget(p0, p1, target) {
    if (!target) {
      return null;
    }
    var dz0 = p0.z - target.z;
    var dz1 = p1.z - target.z;
    var crosses = (dz0 <= 0 && dz1 >= 0) || (dz0 >= 0 && dz1 <= 0);
    if (!crosses) {
      return null;
    }

    var denom = p1.z - p0.z;
    var t;
    if (Math.abs(denom) <= EPSILON) {
      t = 0;
    } else {
      t = clamp((target.z - p0.z) / denom, 0, 1);
    }

    var hitPos = lerpVec3(p0, p1, t);
    hitPos.z = target.z;
    if (hitPos.y < -EPSILON) {
      return null;
    }

    var dx = hitPos.x - target.x;
    var dy = hitPos.y - target.y;
    var radialDistance = Math.hypot(dx, dy);
    if (radialDistance > target.radius + EPSILON) {
      return null;
    }

    return {
      t: t,
      position: hitPos,
      radialDistance: radialDistance,
      score: computeRingScore(radialDistance, target.radius)
    };
  }

  function stepMidpoint(position, velocity, wind, dt) {
    var a0 = computeAcceleration(velocity, wind);
    var halfDt = 0.5 * dt;
    var vHalf = {
      x: velocity.x + a0.x * halfDt,
      y: velocity.y + a0.y * halfDt,
      z: velocity.z + a0.z * halfDt
    };
    var aHalf = computeAcceleration(vHalf, wind);

    return {
      position: {
        x: position.x + vHalf.x * dt,
        y: position.y + vHalf.y * dt,
        z: position.z + vHalf.z * dt
      },
      velocity: {
        x: velocity.x + aHalf.x * dt,
        y: velocity.y + aHalf.y * dt,
        z: velocity.z + aHalf.z * dt
      }
    };
  }

  function launch(options) {
    var opts = options && typeof options === 'object' ? options : {};
    var origin = cloneVec3(opts.origin, { x: 0, y: 1.6, z: 0 });
    var dir = normalizeVec3(opts.direction);
    var draw = clamp(toFiniteNumber(opts.draw, 0), 0, 1);
    var wind = cloneVec3(opts.wind, { x: 0, y: 0, z: 0 });
    var target = normalizeTarget(opts.target);

    var speed = MIN_SPEED + (MAX_SPEED - MIN_SPEED) * draw;
    var velocity = {
      x: dir.x * speed,
      y: dir.y * speed,
      z: dir.z * speed
    };

    return {
      position: origin,
      velocity: velocity,
      status: 'flying',
      score: 0,
      elapsedTime: 0,
      accumulator: 0,
      draw: draw,
      wind: wind,
      target: target,
      hitDistance: null
    };
  }

  function advance(state, elapsedSeconds) {
    if (!state || typeof state !== 'object') {
      throw new TypeError('advance(state, elapsedSeconds) requires a valid state object.');
    }

    var next = cloneState(state);
    if (next.status !== 'flying') {
      return next;
    }

    var dt = toFiniteNumber(elapsedSeconds, 0);
    if (dt <= 0) {
      return next;
    }

    next.accumulator += dt;
    var steps = 0;

    while (next.accumulator + EPSILON >= FIXED_DT && steps < MAX_FLIGHT_STEPS) {
      next.accumulator = Math.max(0, next.accumulator - FIXED_DT);
      steps += 1;

      var p0 = next.position;
      var v0 = next.velocity;
      var integrated = stepMidpoint(p0, v0, next.wind, FIXED_DT);
      var p1 = integrated.position;
      var v1 = integrated.velocity;

      var groundHit = checkSegmentGround(p0, p1);
      var targetHit = checkSegmentTarget(p0, p1, next.target);

      if (targetHit && (!groundHit || targetHit.t <= groundHit.t)) {
        next.position = targetHit.position;
        next.velocity = lerpVec3(v0, v1, targetHit.t);
        next.status = 'target';
        next.score = targetHit.score;
        next.hitDistance = targetHit.radialDistance;
        next.elapsedTime += targetHit.t * FIXED_DT;
        next.accumulator = 0;
        return next;
      }

      if (groundHit) {
        var groundPos = lerpVec3(p0, p1, groundHit.t);
        groundPos.y = 0;
        next.position = groundPos;
        next.velocity = lerpVec3(v0, v1, groundHit.t);
        next.status = 'ground';
        next.score = 0;
        next.hitDistance = null;
        next.elapsedTime += groundHit.t * FIXED_DT;
        next.accumulator = 0;
        return next;
      }

      next.position = p1;
      next.velocity = v1;
      next.elapsedTime += FIXED_DT;
    }

    return next;
  }

  var RangePhysics = {
    launch: launch,
    advance: advance,
    CONSTANTS: {
      FIXED_DT: FIXED_DT,
      GRAVITY: GRAVITY,
      DRAG_COEFF: DRAG_COEFF,
      MIN_SPEED: MIN_SPEED,
      MAX_SPEED: MAX_SPEED
    }
  };

  root.RangePhysics = RangePhysics;
  if (typeof module !== 'undefined' && module.exports) {
    module.exports = RangePhysics;
  }
})(typeof globalThis !== 'undefined' ? globalThis : this);
