(() => {
  "use strict";

  const target = Object.freeze({ x: 0, y: 1.8, z: 16, radius: 1.25 });
  const origin = Object.freeze({ x: 0.52, y: 1.6, z: 0 });
  const tau = Math.PI * 2;
  const clamp = (value, low, high) => Math.min(high, Math.max(low, value));
  const ringColors = ["#e3dfc6", "#f3edd5", "#444d44", "#38433b", "#487c8c", "#5494a1", "#b85e46", "#c9704c", "#ddb64d", "#efca65"];

  function line(ctx, points, color, width) {
    ctx.beginPath();
    ctx.moveTo(points[0][0], points[0][1]);
    for (const [x, y] of points.slice(1)) ctx.lineTo(x, y);
    ctx.strokeStyle = color;
    ctx.lineWidth = width;
    ctx.stroke();
  }

  function disc(ctx, x, y, r, fill) {
    ctx.beginPath();
    ctx.arc(x, y, r, 0, tau);
    ctx.fillStyle = fill;
    ctx.fill();
  }

  function textureRandom() {
    let seed = 3709;
    return () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed / 4294967296;
    };
  }

  function makeFace() {
    const face = document.createElement("canvas");
    face.width = face.height = 256;
    const ctx = face.getContext("2d");
    disc(ctx, 128, 128, 127, "#493f2d");
    disc(ctx, 128, 128, 125, "#b29c6d");
    const random = textureRandom();
    for (let i = 0; i < 180; i++) {
      const a = random() * tau;
      const r = 122 + random() * 3;
      line(ctx, [[128 + r * Math.cos(a), 128 + r * Math.sin(a)], [128 + (r - 3) * Math.cos(a + .009), 128 + (r - 3) * Math.sin(a + .009)]], "#ebd49c", 1);
    }
    ringColors.forEach((color, i) => {
      disc(ctx, 128, 128, 120 * (10 - i) / 10, color);
      ctx.lineWidth = .9;
      ctx.strokeStyle = i === 2 || i === 3 ? "#a7ac98" : "#665a4580";
      ctx.stroke();
    });
    for (let i = 0; i < 2600; i++) {
      const x = random() * 238 - 119;
      const y = random() * 238 - 119;
      if (x * x + y * y > 119 * 119) continue;
      ctx.fillStyle = i % 2 ? "#2c372c18" : "#fff5d91c";
      ctx.fillRect(128 + x, 128 + y, .6 + random() * 1.4, .7);
    }
    line(ctx, [[125.7, 128], [130.3, 128]], "#876c31", .8);
    line(ctx, [[128, 125.7], [128, 130.3]], "#876c31", .8);
    return face;
  }

  class RangeScene {
    constructor(canvas) {
      this.canvas = canvas;
      this.ctx = canvas.getContext("2d");
      this.face = makeFace();
      this.resize();
      this.observer = new ResizeObserver(() => this.resize());
      this.observer.observe(canvas);
    }

    resize() {
      this.w = Math.max(1, this.canvas.clientWidth);
      this.h = Math.max(1, this.canvas.clientHeight);
      this.dpr = Math.min(window.devicePixelRatio || 1, 2);
      this.canvas.width = Math.round(this.w * this.dpr);
      this.canvas.height = Math.round(this.h * this.dpr);
      this.focal = Math.min(this.h * 1.42, this.w * 1.8);
      const near = this.focal / (origin.z + 4), far = this.focal / (target.z + 4);
      const unit = Math.min(this.h / 515, this.w / 452);
      const centerX = this.w * (this.w > this.h * 1.35 ? .484 : .50);
      const centerY = this.h * .455 + 1.8 * far;
      const muzzleX = this.w * (this.w > this.h * 1.2 ? .70 : .735) - 25 * unit;
      const muzzleY = this.h * .88 - 44 * unit;
      // Keep the round target and the foreground arrow on the same camera projection.
      this.cameraX = (origin.x * near - target.x * far - (muzzleX - centerX)) / (near - far);
      this.cameraY = (muzzleY - centerY + origin.y * near - target.y * far) / (near - far);
      this.midX = centerX - (target.x - this.cameraX) * far;
      this.horizon = centerY - (this.cameraY - target.y) * far;
    }

    project(p) {
      const scale = this.focal / Math.max(.35, p.z + 4);
      return { x: this.midX + (p.x - this.cameraX) * scale, y: this.horizon + (this.cameraY - p.y) * scale, scale };
    }

    centerAim() {
      const p = this.project(target);
      return { x: p.x / this.w, y: p.y / this.h };
    }

    direction(aim, sightLift) {
      const center = this.project(target);
      const x = target.x + (aim.x * this.w - center.x) / center.scale;
      const y = target.y - (aim.y * this.h - center.y) / center.scale;
      return { x: (x - origin.x) / target.z, y: (y - origin.y) / target.z + sightLift, z: 1 };
    }

    drawGroundDetails(time, wind, quiet) {
      const ctx = this.ctx;
      const base = this.project({ ...target, y: 0 });
      const s = base.scale;
      ctx.save();
      ctx.translate(base.x, base.y);
      ctx.scale(s, s);
      const shade = ctx.createRadialGradient(-.45, .08, .03, -.5, .08, 2);
      shade.addColorStop(0, "#353f2d77");
      shade.addColorStop(1, "#35463300");
      ctx.save();
      ctx.scale(1, .16);
      ctx.fillStyle = shade;
      ctx.fillRect(-2.8, -2, 5.6, 4);
      ctx.restore();
      for (let i = 0; i < 23; i++) {
        const x = Math.sin(i * 18.29) * 2;
        const y = .05 + .06 * Math.sin(i * 29);
        const sway = quiet ? 0 : Math.sin(time * 1.35 + i) * .014 * Math.sign(wind);
        line(ctx, [[x, y], [x + .055 + sway, y - .05 - (i % 5) * .016]], i % 3 ? "#8a8749" : "#cfb66a", .014);
      }
      ctx.restore();
    }

    drawFlag(time, wind) {
      const ctx = this.ctx;
      const foot = this.project({ x: 2.8, y: 0, z: 16.6 });
      const s = foot.scale;
      ctx.save();
      ctx.translate(foot.x, foot.y);
      ctx.scale(s, s);
      ctx.lineCap = "round";
      line(ctx, [[0, 0], [.015, -2.85]], "#554a32", .075);
      line(ctx, [[.025, -.02], [.045, -2.84]], "#c3ac78", .023);
      disc(ctx, .016, -2.87, .069, "#d4b77b");
      ctx.translate(.02, -2.76);
      ctx.scale(wind < 0 ? -1 : 1, 1);
      const length = .53 + Math.min(Math.abs(wind) * .065, .58);
      const drop = .18 + .06 * Math.sin(time * 4.5);
      const wave = x => Math.sin(x * 7 - time * 5) * .054 * x;
      function ribbon(a, b, color) {
        ctx.beginPath();
        for (let i = 0; i <= 12; i++) {
          const x = a + (b - a) * i / 12;
          const y = x * drop + wave(x);
          if (!i) ctx.moveTo(x * length, y); else ctx.lineTo(x * length, y);
        }
        for (let i = 12; i >= 0; i--) {
          const x = a + (b - a) * i / 12;
          ctx.lineTo(x * length, x * drop + wave(x) + .32 * (1 - x));
        }
        ctx.closePath(); ctx.fillStyle = color; ctx.fill();
      }
      ribbon(0, 1, "#bd613f"); ribbon(.25, .37, "#f3d29a");
      ctx.restore();
    }

    drawTarget(shots, impactAge) {
      const ctx = this.ctx;
      const center = this.project(target);
      const s = center.scale;
      const r = target.radius * s;
      ctx.save();
      ctx.translate(center.x, center.y);
      ctx.scale(s, s);
      ctx.lineCap = "round"; ctx.lineJoin = "round";
      const plank = (a, b, width) => {
        line(ctx, [a, b], "#534731", width);
        line(ctx, [[a[0] + .018, a[1] - .01], [b[0] + .018, b[1] - .01]], "#99805a", width * .62);
        line(ctx, [[a[0] + .034, a[1]], [b[0] + .034, b[1]]], "#c8ad7a", width * .14);
      };
      plank([.25, .32], [1.02, 1.62], .12);
      plank([-.50, .72], [-.73, 1.8], .14);
      plank([.49, .72], [.72, 1.8], .14);
      plank([-.61, 1.35], [.61, 1.35], .075);
      ctx.restore();
      const kick = impactAge < .32 ? Math.sin(impactAge * 65) * Math.exp(-impactAge * 15) * 1.2 : 0;
      ctx.save();
      ctx.translate(kick, 0);
      disc(ctx, center.x + r * .05, center.y + r * .045, r * 1.056, "#645037");
      const half = r * 128 / 120;
      ctx.drawImage(this.face, center.x - half, center.y - half, half * 2, half * 2);
      shots.filter(shot => shot.hit).forEach((shot, index) => {
        const p = this.project(shot.position);
        const dx = r * (.12 + .03 * Math.sin(index * 3.2));
        const dy = r * (.20 + .03 * Math.cos(index * 4.3));
        line(ctx, [[p.x, p.y], [p.x + dx, p.y + dy]], "#3e382a", Math.max(1.3, r * .04));
        line(ctx, [[p.x + dx * .66, p.y + dy * .64], [p.x + dx, p.y + dy]], "#e9d9a3", Math.max(2, r * .065));
        disc(ctx, p.x, p.y, Math.max(1, r * .025), "#282f24");
      });
      ctx.restore();
    }

    drawFlight(shot, trail) {
      const ctx = this.ctx;
      ctx.lineCap = "round";
      const p = this.project(shot.position);
      const tail = this.project({ x: shot.position.x - shot.velocity.x * .018, y: shot.position.y - shot.velocity.y * .018, z: shot.position.z - shot.velocity.z * .018 });
      const pts = trail.map(v => this.project(v)).concat(p);
      for (let i = 1; i < pts.length; i++) {
        const a = i / pts.length;
        line(ctx, [[pts[i - 1].x, pts[i - 1].y], [pts[i].x, pts[i].y]], "rgba(255,239,181," + a * .49 + ")", .8 + 1.8 * a);
      }
      line(ctx, [[tail.x, tail.y], [p.x, p.y]], "#43392a", clamp(p.scale * .035, 1.8, 4));
      line(ctx, [[tail.x, tail.y], [tail.x + (p.x-tail.x) * .35, tail.y + (p.y-tail.y) * .35]], "#f2d789", clamp(p.scale * .055, 2.6, 5));
    }

    drawGroundArrows(shots, behindTarget) {
      const ctx = this.ctx;
      for (const shot of shots) {
        if (shot.hit || (shot.position.z >= target.z) !== behindTarget) continue;
        const p = this.project(shot.position);
        const tail = this.project({ x: shot.position.x + .07, y: .20, z: shot.position.z - .48 });
        line(ctx, [[p.x, p.y], [tail.x, tail.y]], "#51402d", clamp(p.scale * .04, 1.3, 3.4));
        line(ctx, [[tail.x, tail.y], [(tail.x * 2 + p.x) / 3, (tail.y * 2 + p.y) / 3]], "#e0c590", clamp(p.scale * .065, 2.2, 4));
      }
    }

    drawBow(aim, draw, flightAge, hasArrow) {
      const ctx = this.ctx, w = this.w, h = this.h;
      const u = Math.min(h / 515, w / 452);
      const tx = (aim.x - .5) * Math.min(w, 780) * .10;
      const ty = (aim.y - .55) * h * .09;
      const recoil = flightAge < .65 ? Math.sin(flightAge * 40) * Math.exp(-flightAge * 9) : 0;
      const gx = w * (w > h * 1.2 ? .70 : .735) + tx + recoil * 4 * u;
      const gy = h * .88 + ty + recoil * 5 * u;
      ctx.save(); ctx.translate(gx, gy); ctx.scale(u, u); ctx.lineJoin = "round"; ctx.lineCap = "round";
      const topX = 91 + draw * 19, topY = -264 + draw * 10;
      const bottomX = -41 + draw * 19, bottomY = 166 - draw * 5;
      const shelf = { x: 0, y: -24 };
      const sx = (aim.x * w - gx) / u - shelf.x, sy = (aim.y * h - gy) / u - shelf.y;
      const distance = Math.max(1, Math.hypot(sx, sy));
      const ux = sx / distance, uy = sy / distance;
      const tailLength = 43 + draw * 83 + recoil * 7;
      const nx = shelf.x - ux * tailLength, ny = shelf.y - uy * tailLength;
      const path = [[topX, topY], [nx, ny], [bottomX, bottomY]];
      line(ctx, path, "#383e30", 2.6); line(ctx, path, "#dacda2", 1.0);

      // A painted sleeve anchors the foreground silhouette to the player's viewpoint.
      const sleeve = ctx.createLinearGradient(3, 40, 96, 132);
      sleeve.addColorStop(0, "#38483a"); sleeve.addColorStop(.55, "#556856"); sleeve.addColorStop(1, "#253c35");
      ctx.beginPath(); ctx.moveTo(4, 26); ctx.bezierCurveTo(25, 25, 69, 62, 107, 84);
      ctx.lineTo(208, 191); ctx.lineTo(88, 204); ctx.bezierCurveTo(51, 124, 15, 81, -6, 47);
      ctx.closePath(); ctx.fillStyle = sleeve; ctx.fill();
      line(ctx, [[28, 62], [54, 55], [70, 63]], "#78816a", 3);
      line(ctx, [[27, 66], [49, 85], [71, 119]], "#374a3c", 4);

      ctx.beginPath(); ctx.moveTo(topX, topY);
      ctx.bezierCurveTo(topX + 3, topY + 17, 69 + draw * 8, -225, 65, -202);
      ctx.bezierCurveTo(58, -164, 26, -91, 22, -59);
      ctx.bezierCurveTo(20, -39, 27, -26, 15, -16);
      ctx.bezierCurveTo(3, -10, 1, 9, 3, 27);
      ctx.bezierCurveTo(3, 36, -7, 43, -12, 56);
      ctx.bezierCurveTo(-22, 83, -44, 123, -41, 146);
      ctx.quadraticCurveTo(-41, 154, bottomX, bottomY);
      ctx.quadraticCurveTo(-54, 156, -53, 138);
      ctx.bezierCurveTo(-51, 105, -28, 65, -24, 39);
      ctx.bezierCurveTo(-18, 12, -16, -5, -12, -21);
      ctx.bezierCurveTo(-9, -32, -3, -39, -1, -60);
      ctx.bezierCurveTo(5, -110, 38, -167, 51, -206);
      ctx.bezierCurveTo(59, -230, topX - 5, topY + 15, topX - 4, topY - 1);
      ctx.closePath();
      const wood = ctx.createLinearGradient(-35, 0, 70, 25);
      wood.addColorStop(0, "#60412d"); wood.addColorStop(.26, "#b78343"); wood.addColorStop(.52, "#e1b967"); wood.addColorStop(.70, "#c5924b"); wood.addColorStop(1, "#775334");
      ctx.fillStyle = wood; ctx.fill(); ctx.strokeStyle = "#443e2e"; ctx.lineWidth = 2.7; ctx.stroke();
      ctx.save(); ctx.clip();
      for (let i = 0; i < 7; i++) {
        const n = i * 3.2;
        ctx.beginPath(); ctx.moveTo(topX - 8 + n * .5, topY - 4);
        ctx.bezierCurveTo(68 + n * .45, -218, 36 + n, -155, 9 + n, -87);
        ctx.bezierCurveTo(-3 + n, -49, 2 + n, -34, -12 + n, -7);
        ctx.bezierCurveTo(-28 + n, 44, -52 + n, 102, bottomX + n * .2, bottomY + 7);
        ctx.strokeStyle = i % 2 ? "#f5d68d88" : "#80563288"; ctx.lineWidth = i % 2 ? 1 : 1.4; ctx.stroke();
      }
      ctx.restore();
      line(ctx, [[topX - 2, topY + 1], [topX - 3, topY + 6], [topX - 6, topY + 11]], "#3a463b", 4);
      line(ctx, [[topX - 4, topY + 7], [topX, topY + 9]], "#cebd83", 1.1);
      // Layered leather bands remain legible against both the meadow and the dark pines.
      ctx.save(); ctx.translate(-5, 4); ctx.rotate(.23);
      ctx.beginPath(); ctx.roundRect(-10, -29, 19, 59, 5); ctx.fillStyle = "#473a2c"; ctx.fill(); ctx.clip();
      for (let i = 0; i < 10; i++) {
        const y = -32 + i * 7;
        line(ctx, [[-12, y + 4], [12, y - 1]], "#886a48", 3.3);
        line(ctx, [[-12, y + 2.5], [12, y - 2.5]], "#b09362", .8);
      }
      ctx.restore();
      ctx.beginPath(); ctx.moveTo(-8, 9); ctx.quadraticCurveTo(-15, 13, -12, 25);
      ctx.quadraticCurveTo(-10, 35, 4, 40); ctx.lineTo(24, 59);
      ctx.quadraticCurveTo(39, 55, 44, 44); ctx.lineTo(22, 24);
      ctx.quadraticCurveTo(17, 11, 8, 8); ctx.quadraticCurveTo(2, 7, 1, 13);
      ctx.lineTo(7, 21); ctx.quadraticCurveTo(-2, 19, -8, 9); ctx.closePath();
      const glove = ctx.createLinearGradient(-8, 10, 34, 53);
      glove.addColorStop(0, "#b09569"); glove.addColorStop(.47, "#97784f"); glove.addColorStop(1, "#604d36");
      ctx.fillStyle = glove; ctx.fill(); ctx.lineWidth = 1.8; ctx.strokeStyle = "#4c4433"; ctx.stroke();
      line(ctx, [[2, 16], [8, 24], [17, 28]], "#685536", 1.6);
      line(ctx, [[-10, 23], [-4, 30], [2, 31]], "#725d40", 1.2);
      line(ctx, [[19, 52], [31, 48], [40, 40]], "#bc9e6d", 2);
      if (hasArrow) {
        const frontLength = 103 - draw * 62;
        const ax = shelf.x + ux * frontLength, ay = shelf.y + uy * frontLength;
        line(ctx, [[nx, ny], [ax, ay]], "#393a2e", 5.1);
        line(ctx, [[nx - uy, ny + ux], [ax - uy, ay + ux]], "#d2ae6c", 2.0);
        ctx.save(); ctx.translate(ax, ay); ctx.rotate(Math.atan2(uy, ux));
        ctx.beginPath(); ctx.moveTo(5, 0); ctx.lineTo(-6, -2.7); ctx.lineTo(-3, 0); ctx.lineTo(-6, 2.7); ctx.closePath();
        ctx.fillStyle = "#4d625a"; ctx.fill(); ctx.restore();
        ctx.save(); ctx.translate(nx, ny); ctx.rotate(Math.atan2(uy, ux));
        for (const sign of [-1, 1]) {
          ctx.beginPath(); ctx.moveTo(0, 0); ctx.lineTo(7, sign * 5.5); ctx.quadraticCurveTo(18, sign * 5.5, 27, 0);
          ctx.closePath(); ctx.fillStyle = sign < 0 ? "#f0d69d" : "#71938a"; ctx.fill();
          line(ctx, [[7, sign * 4.5], [13, sign * 2.2]], "#536758", .9);
        }
        ctx.restore();
      }
      ctx.restore();
    }

    drawReticle(aim, draw) {
      const ctx = this.ctx;
      const x = aim.x * this.w, y = aim.y * this.h;
      const gap = 7 - 2 * draw, length = 6;
      ctx.lineCap = "round";
      const segments = [[[x - gap - length, y], [x - gap, y]], [[x + gap, y], [x + gap + length, y]], [[x, y - gap - length], [x, y - gap]], [[x, y + gap], [x, y + gap + length]]];
      for (const pts of segments) { line(ctx, pts, "#19392ddb", 3.5); line(ctx, pts, "#fff2ce", 1.45); }
      disc(ctx, x, y, 1.9, "#204034"); disc(ctx, x, y, .9, "#fff5c9");
    }

    paint(view) {
      const ctx = this.ctx;
      ctx.setTransform(this.dpr, 0, 0, this.dpr, 0, 0); ctx.clearRect(0, 0, this.w, this.h);
      this.drawGroundDetails(view.time, view.wind, view.quiet);
      this.drawGroundArrows(view.shots, true);
      if (view.shot && view.shot.position.z >= target.z) this.drawFlight(view.shot, view.trail);
      this.drawFlag(view.quiet ? 0 : view.time, view.wind);
      this.drawTarget(view.shots, view.quiet ? Infinity : view.impactAge);
      this.drawGroundArrows(view.shots, false);
      if (view.shot && view.shot.position.z < target.z) this.drawFlight(view.shot, view.trail);
      this.drawBow(view.aim, view.draw, view.quiet ? Infinity : view.flightAge, view.hasArrow);
      if (view.hasArrow) this.drawReticle(view.aim, view.draw);
    }

    grouping(canvas, shots, selected = -1) {
      const ctx = canvas.getContext("2d");
      const n = canvas.width, mid = n / 2, r = n * 120 / 256;
      ctx.clearRect(0, 0, n, n); ctx.drawImage(this.face, 0, 0, n, n);
      for (const [index, shot] of shots.entries()) {
        if (!shot.hit) continue;
        const x = mid + (shot.position.x - target.x) / target.radius * r;
        const y = mid - (shot.position.y - target.y) / target.radius * r;
        ctx.globalAlpha = selected < 0 || index === selected ? 1 : .28;
        if (index === selected) {
          ctx.beginPath(); ctx.arc(x, y, 10.5, 0, tau); ctx.strokeStyle = "#20392e"; ctx.lineWidth = 2; ctx.stroke();
        }
        disc(ctx, x, y, 5.6, "#f5ebbf"); disc(ctx, x, y, 3.6, "#213b31");
      }
      ctx.globalAlpha = 1;
    }
  }

  globalThis.PineRange = Object.freeze({ RangeScene, target, origin });
})();
