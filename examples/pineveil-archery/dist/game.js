(() => {
  "use strict";

  const $ = id => document.getElementById(id);
  const field = $("field");
  const { RangeScene, target, origin } = globalThis.PineRange;
  const scene = new RangeScene(field);
  const ledger = [...$("ledger").children];
  const help = $("help-dialog"), results = $("results");
  const quietMotion = matchMedia("(prefers-reduced-motion: reduce)");
  const clamp = (n, lo, hi) => Math.max(lo, Math.min(hi, n));
  const winds = [2.0, -3.5, 4.2, -1.5, 2.8, -4.4];
  const fullDrawSeconds = .92;
  const sightLift = .049;
  const roundSize = ledger.length;
  let mode = "ready", round = 0, shots = [], aim = scene.centerAim();
  let wind = 0, drawStart = 0, input = null, activeShot = null, trail = [];
  let clock = 0, launchedAt = -10, settledAt = -10, lastTrailTime = 0;
  let previousFrame = null, lastPercent = -1;
  let engineError = false, audioContext = null;

  function recall(key, fallback) {
    try { return localStorage.getItem("pineveil." + key) ?? fallback; }
    catch { return fallback; }
  }
  function remember(key, value) {
    try { localStorage.setItem("pineveil." + key, String(value)); } catch { /* Local play also works without storage. */ }
  }
  let soundOn = recall("sound", "on") !== "off";
  let best = clamp(Number(recall("best", "0")) || 0, 0, 60);

  function unlockAudio() {
    if (!soundOn) return;
    try {
      const Audio = window.AudioContext || window.webkitAudioContext;
      if (!Audio) return;
      if (!audioContext) audioContext = new Audio();
      if (audioContext.state === "suspended") audioContext.resume().catch(() => {});
    } catch { /* Sound is optional on restricted devices. */ }
  }

  function note(startHz, endHz, duration, level, shape, offset = 0) {
    if (!soundOn || !audioContext || audioContext.state !== "running") return;
    const at = audioContext.currentTime + offset;
    const osc = audioContext.createOscillator(), volume = audioContext.createGain();
    osc.type = shape;
    osc.frequency.setValueAtTime(startHz, at);
    osc.frequency.exponentialRampToValueAtTime(endHz, at + duration);
    volume.gain.setValueAtTime(.0001, at);
    volume.gain.exponentialRampToValueAtTime(level, at + .006);
    volume.gain.exponentialRampToValueAtTime(.0001, at + duration);
    osc.connect(volume); volume.connect(audioContext.destination);
    osc.onended = () => { osc.disconnect(); volume.disconnect(); };
    osc.start(at); osc.stop(at + duration + .01);
  }

  function soundIcon() {
    $("sound").querySelector("use").setAttribute("href", soundOn ? "#i-sound" : "#i-muted");
    $("sound").setAttribute("aria-pressed", String(soundOn));
    $("sound-text").textContent = soundOn ? "音效开" : "音效关";
  }
  $("sound").addEventListener("click", () => {
    soundOn = !soundOn;
    remember("sound", soundOn ? "on" : "off"); soundIcon(); unlockAudio();
  });

  function setCue(message) {
    if ($("cue-text").textContent !== message) $("cue-text").textContent = message;
  }
  function setGauge(amount) {
    const percent = Math.round(amount * 100);
    if (percent === lastPercent) return;
    lastPercent = percent;
    $("draw-readout").textContent = percent + "%";
    $("draw-fill").style.transform = "scaleX(" + amount + ")";
  }
  function announce(message) { $("announcement").textContent = message; }
  function sum() { return shots.reduce((total, s) => total + s.score, 0); }
  function selectWind() {
    wind = winds[((round - 1) * 2 + shots.length) % winds.length];
    $("wind-label").textContent = (Math.abs(wind) > 3 ? "侧风" : "微风") + (wind > 0 ? "向右" : "向左");
  }

  function updateLedger() {
    ledger.forEach((li, i) => {
      const shot = shots[i];
      li.className = shot ? (shot.score >= 9 ? "done gold" : "done") : (i === shots.length ? "current" : "");
      li.lastElementChild.textContent = shot ? String(shot.score) : "—";
      li.setAttribute("aria-label", "第 " + (i + 1) + " 箭，" + (shot ? shot.score + " 环" : "待发"));
    });
    $("total").textContent = String(sum());
    $("round-label").textContent = "第 " + round + " 局";
    $("arrow-count").textContent = shots.length === roundSize ? "六箭完毕" : "第 " + (shots.length + 1) + " / " + roundSize + " 箭";
  }

  function returnFocus() { field.focus({ preventScroll: true }); }
  function forgetInput() {
    const previous = input;
    input = null;
    if (previous?.id != null && field.hasPointerCapture(previous.id)) field.releasePointerCapture(previous.id);
  }
  function resetRound(focus = true) {
    if (results.open) results.close();
    if (help.open) help.close();
    forgetInput();
    round++; shots = []; activeShot = null; trail = []; mode = "ready";
    launchedAt = settledAt = -10;
    aim = scene.centerAim();
    $("shot-call").hidden = true;
    selectWind(); updateLedger(); setGauge(0);
    setCue("按住蓄力，松开发射");
    announce("第 " + round + " 局开始，共六箭。");
    if (focus) returnFocus();
  }
  $("restart").addEventListener("click", () => resetRound());
  $("again").addEventListener("click", () => resetRound());

  function showResults() {
    if (results.open) return;
    const total = sum(), hits = shots.filter(s => s.hit).length;
    best = Math.max(best, total); remember("best", best);
    $("result-score").textContent = String(total);
    const hitsText = "命中 " + hits + " / " + roundSize + " 箭";
    $("result-hits").textContent = hitsText;
    $("result-best").textContent = "个人最佳  " + best + " 环";
    let selected = -1;
    $("result-ledger").replaceChildren(...shots.map((s, i) => {
      const cell = document.createElement("li");
      const button = document.createElement("button");
      const label = document.createElement("span"), value = document.createElement("b");
      label.textContent = String(i + 1).padStart(2, "0"); value.textContent = String(s.score);
      button.type = "button";
      button.title = "查看第 " + (i + 1) + " 箭落点";
      button.setAttribute("aria-label", button.title + "，" + s.score + " 环");
      button.setAttribute("aria-pressed", "false");
      button.addEventListener("click", () => {
        selected = selected === i ? -1 : i;
        [...$("result-ledger").querySelectorAll("button")].forEach((b, j) => b.setAttribute("aria-pressed", String(j === selected)));
        $("result-hits").textContent = selected === -1 ? hitsText : "第 " + (i + 1) + " 箭 · " + (s.hit ? s.score + " 环" : "脱靶");
        scene.grouping($("grouping"), shots, selected);
      });
      button.append(label, value); cell.append(button); return cell;
    }));
    scene.grouping($("grouping"), shots);
    $("grouping").setAttribute("aria-label", "本局六箭，" + hits + " 箭命中，靶面显示命中位置。");
    results.showModal();
    $("again").focus({ preventScroll: true });
  }

  function cancelDraw() {
    if (mode !== "drawing") return;
    forgetInput(); mode = "ready"; setGauge(0); setCue("按住蓄力，松开发射");
  }
  $("help").addEventListener("click", () => { cancelDraw(); help.showModal(); });
  document.querySelectorAll("[data-close]").forEach(btn => btn.addEventListener("click", () => btn.closest("dialog").close()));
  for (const dialog of [help, results]) {
    dialog.addEventListener("close", () => { previousFrame = null; returnFocus(); });
    dialog.addEventListener("click", e => {
      if (e.target !== dialog) return;
      const box = dialog.getBoundingClientRect();
      if (e.clientX < box.left || e.clientX > box.right || e.clientY < box.top || e.clientY > box.bottom) dialog.close();
    });
  }

  function focusMode(on) {
    document.body.classList.toggle("focus-mode", on);
    $("fullscreen").querySelector("use").setAttribute("href", on ? "#i-collapse" : "#i-expand");
    const label = on ? "退出全屏" : "全屏靶场";
    $("fullscreen").setAttribute("aria-label", label); $("fullscreen").title = label;
  }
  $("fullscreen").addEventListener("click", async () => {
    cancelDraw();
    if (document.body.classList.contains("focus-mode")) {
      focusMode(false);
      if (document.fullscreenElement) await document.exitFullscreen().catch(() => {});
    } else {
      focusMode(true);
      if (document.documentElement.requestFullscreen) await document.documentElement.requestFullscreen().catch(() => {});
    }
    returnFocus();
  });
  document.addEventListener("fullscreenchange", () => focusMode(Boolean(document.fullscreenElement)));

  function amountAt(now) {
    return clamp((now - drawStart) / (1000 * fullDrawSeconds), 0, 1);
  }
  function beginDraw(source) {
    if (help.open || results.open) return false;
    if (mode === "finished") { showResults(); return false; }
    if (mode !== "ready") return false;
    drawStart = performance.now(); input = source; mode = "drawing";
    unlockAudio(); setCue("正在蓄力"); return true;
  }
  function release() {
    if (mode !== "drawing") return;
    const amount = amountAt(performance.now());
    forgetInput(); setGauge(0);
    if (!globalThis.RangePhysics) {
      mode = "ready"; engineError = true;
      setCue("请完整打开游戏文件"); announce("物理模块未载入，请从完整游戏目录打开 index.html。");
      return;
    }
    engineError = false;
    activeShot = globalThis.RangePhysics.launch({
      origin: { ...origin }, direction: scene.direction(aim, sightLift), draw: amount,
      wind: { x: wind, y: 0, z: 0 }, target: { ...target }
    });
    trail = [{ ...activeShot.position }];
    launchedAt = lastTrailTime = clock; mode = "flight";
    setCue("箭矢飞行中");
    note(248 + amount * 80, 64, .17, .105, "triangle");
    note(830, 310, .065, .032, "sine");
  }
  function settle() {
    if (mode !== "flight" || !activeShot) return;
    const hit = activeShot.status === "target";
    const score = hit ? activeShot.score : 0;
    shots.push({ hit, score, position: { ...activeShot.position } });
    activeShot = null; mode = "settling"; settledAt = clock;
    const message = hit ? score + " 环" : "脱靶";
    $("shot-call").textContent = message; $("shot-call").hidden = false;
    setCue(shots.length === roundSize ? "本轮完成" : "已记录落点");
    updateLedger(); announce("第 " + shots.length + " 箭" + message + "，本轮共 " + sum() + " 环。");
    note(hit ? 148 : 85, 40, hit ? .13 : .10, .13, "triangle");
    if (score >= 9) note(698, 698, .27, .045, "sine", .045);
  }
  function setAim(x, y) {
    aim = { x: clamp(x, .025, .975), y: clamp(y, .055, .96) };
  }
  function applyPointer(e) {
    const box = field.getBoundingClientRect();
    if (e.pointerType === "touch") {
      if (input?.id !== e.pointerId) return;
      setAim(input.aim.x + (e.clientX - input.startX) / box.width, input.aim.y + (e.clientY - input.startY) / box.height);
    } else {
      setAim((e.clientX - box.left) / box.width, (e.clientY - box.top) / box.height);
    }
  }
  field.addEventListener("pointerdown", e => {
    if (!e.isPrimary || e.button !== 0) return;
    e.preventDefault(); returnFocus();
    if (!beginDraw({ id: e.pointerId, aim: { ...aim }, startX: e.clientX, startY: e.clientY })) return;
    field.setPointerCapture(e.pointerId); applyPointer(e);
  });
  field.addEventListener("pointermove", e => {
    if (!e.isPrimary || (mode !== "ready" && mode !== "drawing")) return;
    if (mode === "drawing" && input?.id !== e.pointerId) return;
    applyPointer(e);
  });
  field.addEventListener("pointerup", e => {
    if (input?.id !== e.pointerId) return;
    e.preventDefault(); applyPointer(e); release();
  });
  field.addEventListener("pointercancel", e => { if (input?.id === e.pointerId) cancelDraw(); });
  field.addEventListener("lostpointercapture", e => { if (input?.id === e.pointerId) cancelDraw(); });
  field.addEventListener("contextmenu", e => e.preventDefault());

  const directionKeys = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };
  document.addEventListener("keydown", e => {
    if (help.open || results.open || e.altKey || e.metaKey || e.ctrlKey) return;
    if (e.key === "Escape") {
      if (mode === "drawing") cancelDraw();
      else if (!document.fullscreenElement) focusMode(false);
      return;
    }
    if (e.target.closest?.("button, input, a, textarea")) return;
    if (e.code === "Space") {
      e.preventDefault(); if (!e.repeat) beginDraw({ keyboard: true }); return;
    }
    const dir = directionKeys[e.key];
    if (!dir || (mode !== "ready" && mode !== "drawing")) return;
    e.preventDefault();
    const step = e.shiftKey ? 1.6 : 5;
    setAim(aim.x + step * dir[0] / scene.w, aim.y + step * dir[1] / scene.h);
  });
  document.addEventListener("keyup", e => {
    if (e.code === "Space" && input?.keyboard) { e.preventDefault(); release(); }
  });
  window.addEventListener("blur", cancelDraw);
  document.addEventListener("visibilitychange", () => { if (document.hidden) cancelDraw(); previousFrame = null; });

  function frame(now) {
    const dt = previousFrame == null ? 0 : clamp((now - previousFrame) / 1000, 0, .12);
    previousFrame = now;
    const paused = help.open || results.open || document.hidden;
    if (!paused) {
      clock += dt;
      if (mode === "flight") {
        activeShot = globalThis.RangePhysics.advance(activeShot, dt);
        if (clock - lastTrailTime >= .022) {
          trail.push({ ...activeShot.position });
          if (trail.length > 9) trail.shift();
          lastTrailTime = clock;
        }
        if (activeShot.status !== "flying") settle();
      }
      if (mode === "settling" && clock - settledAt > .76) {
        $("shot-call").hidden = true;
        if (shots.length === roundSize) {
          mode = "finished"; setCue("点击靶场查看成绩"); showResults();
        } else {
          mode = "ready"; selectWind(); setCue("按住蓄力，松开发射");
        }
      }
      const draw = mode === "drawing" ? amountAt(now) : 0;
      setGauge(draw);
      if (mode === "drawing" && draw >= 1) setCue("蓄力已满，松开发射");
      if (engineError && mode === "ready") setCue("请完整打开游戏文件");
      scene.paint({ time: clock, quiet: quietMotion.matches, aim, draw, wind, shot: activeShot, trail, shots,
        impactAge: shots.length && shots.at(-1).hit ? clock - settledAt : Infinity, flightAge: clock - launchedAt,
        hasArrow: mode === "ready" || mode === "drawing" });
    }
    requestAnimationFrame(frame);
  }
  soundIcon(); resetRound(false); requestAnimationFrame(frame);
})();
